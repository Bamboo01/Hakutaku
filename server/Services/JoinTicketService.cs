/*!************************************************************************
\file   JoinTicketService.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   29th November 2026
\brief  This file defines JoinTicketService, which hands out and redeems
        join tickets. A player asks for one just before connecting to a
        game server and gives that to the server instead of their session
        token. The server trades it for the player's id. A ticket is tied
        to one listing (or, with none, to any official server), lasts two
        minutes and is deleted when redeemed, so a server that gets one can
        learn who the player is and nothing more: it can't act as the
        player on Hakutaku or use the ticket on another server.

        Used by GetJoinTicket.cs and RedeemJoinTicket.cs. Uses
        ServerBrowserService for what is joinable and who owns a listing,
        and stores JoinTicket rows through Db.
**************************************************************************/
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using server.Auth;
using server.Constants;
using server.Hosting;
using server.Models;

namespace server.Services
{
    public sealed record IssuedJoinTicket(string Ticket, DateTime ExpiresAt);

    public enum RedeemOutcome
    {
        Redeemed,
        // every problem with the ticket itself, so a player can't learn anything by trying tickets
        InvalidTicket,
        // the caller has no listing at its address and that game port
        NotListed,
        ListingOwned,
        AddressNotPublic,
        KeylessDisabled,
    }

    public sealed record RedeemResult(RedeemOutcome Outcome, Guid PlayerId = default, string? DisplayName = null);

    public class JoinTicketService(Db db, TimeProvider time, ServerBrowserService browser)
    {
        // a ticket for the listing with this id, or the one at this address and game port, if players can see
        // it. with none of them, a ticket any official server may redeem. null when the listing isn't joinable
        // (gone, stale, hidden, or community while those are switched off), which the client answers by
        // refreshing its list
        public async Task<IssuedJoinTicket?> Issue(long sessionId, long? listingId, string? address, int? gamePort)
        {
            var now = time.UtcNow();
            var forListing = listingId is not null || address is not null;

            // who owned it when the player asked. under the lock it must still be the same owner, so a ticket
            // is only ever good for the server the player chose
            var seen = forListing ? await FindVisible(listingId, address, gamePort, now) : null;
            if (forListing && seen is null) return null;

            var ticket = Limits.JoinTicketPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            var expiresAt = now + Limits.JoinTicketTtl;
            long? target = seen?.Id;

            await using var transaction = await db.Database.BeginTransactionAsync();
            if (seen is not null)
            {
                // a takeover deletes the old owner's tickets while holding this, so a ticket can't be added
                // between that delete and the new owner taking over
                await browser.LockAddress(seen.Address);
                var unchanged = await browser.Visible(now)
                    .AnyAsync(l => l.Id == seen.Id && l.ServerKeyId == seen.ServerKeyId && l.OwnerTokenSha256 == seen.OwnerTokenSha256);
                if (!unchanged) return null;
            }

            // there is no background job: expired tickets go as new ones are asked for. and a player's earlier
            // unredeemed ticket for the same server is replaced, so asking again and again doesn't pile them up
            await db.JoinTickets.Where(t => t.ExpiresAt <= now).ExecuteDeleteAsync();
            await db.JoinTickets.Where(t => t.SessionId == sessionId && t.ListingId == target).ExecuteDeleteAsync();

            db.JoinTickets.Add(new JoinTicket { TicketSha256 = TokenHasher.Hash(ticket), SessionId = sessionId, ListingId = target, ExpiresAt = expiresAt });
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException e) when (DbErrors.IsForeignKeyViolation(e))
            {
                // the listing was removed (by its server, or by the stale-row cleanup) after the check, or the
                // player signed out: either way there's nothing to join with it
                return null;
            }
            await transaction.CommitAsync();
            return new IssuedJoinTicket(ticket, expiresAt);
        }

        // keyId is the server key that called (the keyed route) or null (a community server). gamePort is the
        // caller's listing: its tickets are the ones it may redeem. a keyed server may leave it out, and then
        // only redeems tickets for any official server. the caller's listing is found first, without looking
        // at the ticket, so a setup problem (not listed, taken over) is told apart from a bad ticket
        public async Task<RedeemResult> Redeem(IPAddress caller, long? keyId, int? gamePort, string? listingToken, string? ticket)
        {
            if (keyId is null && !browser.AllowKeyless) return new(RedeemOutcome.KeylessDisabled);

            // no listing has id 0 (ids start at 1), so without one only the any-official-server tickets match
            long listingId = 0;
            if (gamePort is int port)
            {
                var own = await browser.FindOwn(caller, keyId, port, listingToken);
                switch (own.Outcome)
                {
                    case RemoveOutcome.AddressNotPublic: return new(RedeemOutcome.AddressNotPublic);
                    case RemoveOutcome.NotFound: return new(RedeemOutcome.NotListed);
                    case RemoveOutcome.ListingOwned: return new(RedeemOutcome.ListingOwned);
                }
                listingId = own.Id;
            }
            else if (keyId is null)
            {
                return new(RedeemOutcome.NotListed);
            }

            var trimmed = ticket?.Trim();
            if (trimmed is null || trimmed.Length > Limits.JoinTicketMaxLength || !trimmed.StartsWith(Limits.JoinTicketPrefix, StringComparison.Ordinal))
                return new(RedeemOutcome.InvalidTicket);

            var hash = TokenHasher.Hash(trimmed);
            var now = time.UtcNow();
            var anyOfficial = keyId is not null;
            var hit = await db.JoinTickets
                .Where(t => t.TicketSha256 == hash && t.ExpiresAt > now && (t.ListingId == listingId || (anyOfficial && t.ListingId == null)))
                .Join(db.PlayerSessions.Where(s => s.RevokedAt == null && s.ExpiresAt > now), t => t.SessionId, s => s.Id, (t, s) => s.PlayerId)
                .Join(db.Players, id => id, p => p.Id, (id, p) => new { p.Id, p.DisplayName })
                .FirstOrDefaultAsync();
            if (hit is null) return new(RedeemOutcome.InvalidTicket);

            // works once: of two servers redeeming the same ticket at once, only the one whose delete finds it
            // wins. a refused attempt above deleted nothing, so a wrong server trying it doesn't burn it
            var taken = await db.JoinTickets.Where(t => t.TicketSha256 == hash).ExecuteDeleteAsync();
            return taken == 1 ? new(RedeemOutcome.Redeemed, hit.Id, hit.DisplayName) : new(RedeemOutcome.InvalidTicket);
        }

        sealed record Seen(long Id, string Address, long? ServerKeyId, byte[]? OwnerTokenSha256);

        async Task<Seen?> FindVisible(long? listingId, string? address, int? gamePort, DateTime now)
        {
            var rows = browser.Visible(now);
            if (listingId is long id)
            {
                rows = rows.Where(l => l.Id == id);
            }
            else
            {
                // the same text a heartbeat stores, so "::ffff:203.0.113.9" finds "203.0.113.9"
                if (!IPAddress.TryParse(address, out var ip) || gamePort is not int port) return null;
                var normal = ServerBrowserRules.Normalize(ip).ToString();
                rows = rows.Where(l => l.Address == normal && l.GamePort == port);
            }
            return await rows.Select(l => new Seen(l.Id, l.Address, l.ServerKeyId, l.OwnerTokenSha256)).FirstOrDefaultAsync();
        }
    }
}
