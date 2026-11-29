/*!************************************************************************
\file   ServerBrowserService.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines ServerBrowserService, which keeps the server
        browser's listings. A heartbeat is an upsert of everything a server
        says about itself, under the address Hakutaku saw it come from. A
        new listing is shown only after its query port answers an HKQ ping,
        and that is checked again every 10 minutes. Who owns a live listing
        decides who may change or remove it: its server key, or the holder
        of its listing token for a keyless one.

        Used by the routes in Endpoints/Browser. Works on ServerListing rows
        through Db, pings with IServerQueryProbe, and uses the checks in
        ServerBrowserRules.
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
    public enum HeartbeatRefusal
    {
        None,
        KeylessDisabled,
        AddressNotPublic,
        ListingOwned,
        TooManyListings,
        QueryUnreachable,
        ProbeBusy,
    }

    public enum RemoveOutcome
    {
        Removed,
        NotFound,
        ListingOwned,
        AddressNotPublic,
    }

    // the caller's own listing at its address and a game port, as Remove and redeeming a join ticket find it.
    // Outcome is Removed when it is the caller's (the name fits Remove, where it came from)
    public sealed record OwnListing(RemoveOutcome Outcome, long Id = 0, long? ServerKeyId = null, byte[]? OwnerTokenSha256 = null);

    // why the admin page says a listing is or isn't in the list players see
    public enum ListingStatus
    {
        Visible,
        // no heartbeat in the last 90 seconds
        Stale,
        // an official listing whose key was revoked or has expired
        KeyRevoked,
        // a community listing while ServerBrowser:AllowKeyless is off
        CommunityOff,
        // its query port hasn't answered a ping in 25 minutes
        Unverified,
    }

    // one listing as the admin page shows it: the row, the name of its key (official only), whether players
    // see it and if not why, and how many unexpired join tickets are waiting on it
    public sealed record AdminListing(ServerListing Row, string? KeyName, ListingStatus Status, int PendingTickets);

    // every listing in the table, visible or not, and the join tickets not yet used. tickets for any official
    // server aren't tied to a listing, so they are counted on their own
    public sealed record AdminBrowserView(DateTime GeneratedAt, List<AdminListing> Listings, int PendingTickets, int PendingAnyOfficialTickets);

    // what a heartbeat did. NewToken is only set when a community listing was just made: it is the one time
    // the token is ever shown. QueryReachable is false when the regular recheck of the query port failed;
    // the listing is kept, and hidden only if that goes on for 25 minutes
    public sealed record HeartbeatResult(HeartbeatRefusal Refusal, string Address, ServerListing? Listing = null, string? NewToken = null, bool QueryReachable = true);

    public class ServerBrowserService(Db db, TimeProvider time, IServerQueryProbe probe, IConfiguration config)
    {
        // the sdk sends a heartbeat this often (the server tells it in every answer)
        public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);
        // three missed heartbeats and the listing is hidden, and no longer owned by anyone
        public static readonly TimeSpan ListingTtl = TimeSpan.FromSeconds(90);
        // a listing's query port is pinged again once its last good ping is this old
        public static readonly TimeSpan ReverifyAfter = TimeSpan.FromMinutes(10);
        // and it is hidden once its last good ping is this old, so a server gets 15 minutes of retries
        // (about 30 heartbeats) before one bad patch of udp takes it off the list
        public static readonly TimeSpan VerifiedTtl = TimeSpan.FromMinutes(25);
        // rows not heard from for this long are deleted, by the next heartbeat from anyone
        public static readonly TimeSpan DeleteAfter = TimeSpan.FromMinutes(10);

        public bool VerifyQueryPort => config.GetValue(ConfigKeys.BrowserVerifyQueryPort, true);
        public bool AllowPrivateAddresses => config.GetValue(ConfigKeys.BrowserAllowPrivateAddresses, false);
        public bool AllowKeyless => config.GetValue(ConfigKeys.BrowserAllowKeyless, true);

        // keyId is the server key that sent it (an official listing) or null (a community one). token is the
        // listing token a community server got on its first heartbeat, if it has one
        public Task<HeartbeatResult> Heartbeat(IPAddress caller, long? keyId, ListingInfo info, string? token) =>
            Heartbeat(caller, keyId, info, token, forceProbe: false);

        async Task<HeartbeatResult> Heartbeat(IPAddress caller, long? keyId, ListingInfo info, string? token, bool forceProbe)
        {
            var ip = ServerBrowserRules.Normalize(caller);
            var address = ip.ToString();
            if (keyId is null && !AllowKeyless) return new(HeartbeatRefusal.KeylessDisabled, address);
            if (!AllowPrivateAddresses && !ServerBrowserRules.IsPublic(ip)) return new(HeartbeatRefusal.AddressNotPublic, address);

            var tokenHash = string.IsNullOrEmpty(token) ? null : TokenHasher.Hash(token);
            var now = time.UtcNow();

            // first without a lock, so a refusal is cheap and the probe (up to 2 seconds) never runs while a
            // transaction holds a connection and the lock
            var before = await Find(address, info.GamePort, now, track: false);
            var owner = OwnerOf(before, keyId, tokenHash, now);
            if (owner == Owner.Other) return new(HeartbeatRefusal.ListingOwned, address);
            if (keyId is null && owner != Owner.Caller && await KeylessCount(address, info.GamePort, now) >= Limits.KeylessListingsPerAddress)
                return new(HeartbeatRefusal.TooManyListings, address);

            // a listing the caller doesn't own yet, or one moving to another query port, must answer before it
            // is shown. one it already owns is only rechecked now and then, and a failed recheck doesn't refuse
            var fresh = owner != Owner.Caller || before!.Row.QueryPort != info.QueryPort;
            var verified = false;
            var reachable = true;
            if (!VerifyQueryPort)
            {
                verified = true;
            }
            else if (fresh || forceProbe || before!.Row.LastVerifiedAt <= now - ReverifyAfter)
            {
                switch (await probe.Probe(ip, info.QueryPort))
                {
                    case ProbeResult.Answered:
                        verified = true;
                        break;
                    case ProbeResult.Busy:
                        // nothing was learned. a new listing has to wait, an existing one is checked next time
                        if (fresh) return new(HeartbeatRefusal.ProbeBusy, address);
                        break;
                    default:
                        if (fresh) return new(HeartbeatRefusal.QueryUnreachable, address);
                        reachable = false;
                        break;
                }
            }

            await using var transaction = await db.Database.BeginTransactionAsync();

            // heartbeats for one address take turns, so two at once can't both squeeze under the per-address
            // cap or both claim the same listing
            await LockAddress(address);

            // the cleanup: there is no background job, the heartbeats do it as they come in
            var deleteBefore = now - DeleteAfter;
            await db.ServerListings.Where(l => l.LastHeartbeatAt < deleteBefore).ExecuteDeleteAsync();

            // the same checks again, now nothing can change under us
            var found = await Find(address, info.GamePort, now, track: true);
            owner = OwnerOf(found, keyId, tokenHash, now);
            if (owner == Owner.Other) return new(HeartbeatRefusal.ListingOwned, address);
            if (keyId is null && owner != Owner.Caller && await KeylessCount(address, info.GamePort, now) >= Limits.KeylessListingsPerAddress)
                return new(HeartbeatRefusal.TooManyListings, address);

            var freshNow = owner != Owner.Caller || found!.Row.QueryPort != info.QueryPort;
            if (freshNow && !verified)
            {
                // the listing changed hands between the two looks (its owner removed it, say), and this one was
                // never pinged. start over and ping it, once
                await transaction.RollbackAsync();
                if (forceProbe) return new(HeartbeatRefusal.QueryUnreachable, address);
                return await Heartbeat(caller, keyId, info, token, forceProbe: true);
            }

            string? newToken = null;
            var row = found?.Row;
            if (row is null)
            {
                row = new ServerListing { Address = address, GamePort = info.GamePort };
                db.ServerListings.Add(row);
            }
            if (owner != Owner.Caller)
            {
                // a new listing, or one nobody owns any more (stale, or a community one a server key is taking
                // over). the existing row is reused so its id doesn't change for no reason
                row.CreatedAt = now;
                row.ServerKeyId = keyId;
                // tickets players got for the old owner must not work for the new one. the row (and its id) is
                // kept, so the foreign key's cascade doesn't do this. a ticket being issued right now waits for
                // the address lock (JoinTicketService), so it can't slip in after this
                if (found is not null)
                    await db.JoinTickets.Where(t => t.ListingId == row.Id).ExecuteDeleteAsync();
                if (keyId is null)
                {
                    newToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                    row.OwnerTokenSha256 = TokenHasher.Hash(newToken);
                }
                else
                {
                    row.OwnerTokenSha256 = null;
                }
            }

            row.QueryPort = info.QueryPort;
            row.Name = info.Name;
            row.Map = info.Map;
            row.Mode = info.Mode;
            row.Version = info.Version;
            row.Players = info.Players;
            row.MaxPlayers = info.MaxPlayers;
            row.HasPassword = info.HasPassword;
            row.Tags = info.Tags;
            row.LastHeartbeatAt = now;
            if (verified) row.LastVerifiedAt = now;

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return new(HeartbeatRefusal.None, address, row, newToken, reachable);
        }

        // removes the caller's own listing at its address and game port: the same key, or the community
        // listing's token. a server calls it as it shuts down, so players don't see it for another 90 seconds
        public async Task<RemoveOutcome> Remove(IPAddress caller, long? keyId, int gamePort, string? token)
        {
            var own = await FindOwn(caller, keyId, gamePort, token);
            if (own.Outcome != RemoveOutcome.Removed) return own.Outcome;

            // by id and owner, so a heartbeat that took the listing over in the meantime keeps it
            var removed = await db.ServerListings
                .Where(l => l.Id == own.Id && l.ServerKeyId == own.ServerKeyId && l.OwnerTokenSha256 == own.OwnerTokenSha256)
                .ExecuteDeleteAsync();
            return removed > 0 ? RemoveOutcome.Removed : RemoveOutcome.ListingOwned;
        }

        // the caller's listing at the address the request came from and this game port: its key's, or for a
        // community one, the one whose token it sent. it never looks at liveness: a server that missed a few
        // heartbeats still owns its listing until someone else takes it
        public async Task<OwnListing> FindOwn(IPAddress caller, long? keyId, int gamePort, string? token)
        {
            var ip = ServerBrowserRules.Normalize(caller);
            if (!AllowPrivateAddresses && !ServerBrowserRules.IsPublic(ip)) return new(RemoveOutcome.AddressNotPublic);
            var address = ip.ToString();

            var row = await db.ServerListings.AsNoTracking()
                .Where(l => l.Address == address && l.GamePort == gamePort)
                .Select(l => new { l.Id, l.ServerKeyId, l.OwnerTokenSha256 })
                .FirstOrDefaultAsync();
            if (row is null) return new(RemoveOutcome.NotFound);

            var mine = keyId is not null
                ? row.ServerKeyId == keyId
                : row.ServerKeyId is null && token is { Length: > 0 } && row.OwnerTokenSha256 is not null
                    && CryptographicOperations.FixedTimeEquals(row.OwnerTokenSha256, TokenHasher.Hash(token));
            return mine
                ? new(RemoveOutcome.Removed, row.Id, row.ServerKeyId, row.OwnerTokenSha256)
                : new(RemoveOutcome.ListingOwned);
        }

        // what players see: heard from in the last 90 seconds, query port answered in the last 25 minutes, and
        // for an official listing a key that is still good, so revoking or expiring a key hides its servers at
        // once. official first, then the fullest. community listings are hidden while AllowKeyless is off
        public Task<List<ServerListing>> List(string? version, bool? officialOnly)
        {
            var rows = Visible(time.UtcNow(), officialOnly == true);
            if (!string.IsNullOrWhiteSpace(version))
            {
                var wanted = version.Trim();
                rows = rows.Where(l => l.Version == wanted);
            }

            return rows
                .OrderBy(l => l.ServerKeyId == null)
                .ThenByDescending(l => l.Players)
                .ThenBy(l => l.Name)
                .ThenBy(l => l.Id)
                .Take(Limits.ListingPageSize)
                .ToListAsync();
        }

        // the listings players can see, and so the only ones a join ticket can be had for. the list and
        // JoinTicketService both use this, so the two can't disagree about what is joinable
        public IQueryable<ServerListing> Visible(DateTime now, bool officialOnly = false)
        {
            var liveSince = now - ListingTtl;
            var verifiedSince = now - VerifiedTtl;
            var keyless = AllowKeyless && !officialOnly;

            return db.ServerListings.AsNoTracking()
                .Where(l => l.LastHeartbeatAt > liveSince && l.LastVerifiedAt > verifiedSince)
                .Where(l => l.ServerKeyId == null
                    ? keyless
                    : db.ServerKeys.Any(k => k.Id == l.ServerKeyId && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now)));
        }

        // for the admin page: every row, hidden ones too. whether players see it comes from Visible itself, so
        // the page can't disagree with the list; only the reason a hidden one is hidden is worked out here.
        // rows aren't paged: one not heard from in 10 minutes is deleted by the next heartbeat
        public async Task<AdminBrowserView> AdminView()
        {
            var now = time.UtcNow();
            var visible = (await Visible(now).Select(l => l.Id).ToListAsync()).ToHashSet();

            var rows = await db.ServerListings.AsNoTracking()
                .Select(l => new
                {
                    Row = l,
                    Key = db.ServerKeys.Where(k => k.Id == l.ServerKeyId)
                        .Select(k => new { k.Name, Active = k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now) })
                        .FirstOrDefault(),
                })
                .ToListAsync();

            var tickets = await db.JoinTickets.AsNoTracking()
                .Where(t => t.ExpiresAt > now)
                .GroupBy(t => t.ListingId)
                .Select(g => new { ListingId = g.Key, Count = g.Count() })
                .ToListAsync();
            var perListing = tickets.Where(t => t.ListingId is not null).ToDictionary(t => t.ListingId!.Value, t => t.Count);

            var listings = rows
                .Select(r => new AdminListing(
                    r.Row,
                    r.Key?.Name,
                    visible.Contains(r.Row.Id) ? ListingStatus.Visible : HiddenBecause(r.Row, r.Key?.Active == true, now),
                    perListing.GetValueOrDefault(r.Row.Id)))
                .OrderBy(l => l.Status != ListingStatus.Visible)
                .ThenBy(l => l.Row.ServerKeyId == null)
                .ThenByDescending(l => l.Row.Players)
                .ThenBy(l => l.Row.Name)
                .ThenBy(l => l.Row.Id)
                .ToList();

            return new AdminBrowserView(now, listings, tickets.Sum(t => t.Count), tickets.FirstOrDefault(t => t.ListingId is null)?.Count ?? 0);
        }

        // the first rule in Visible that the row breaks
        ListingStatus HiddenBecause(ServerListing row, bool keyActive, DateTime now)
        {
            if (row.LastHeartbeatAt <= now - ListingTtl) return ListingStatus.Stale;
            if (row.ServerKeyId is not null && !keyActive) return ListingStatus.KeyRevoked;
            if (row.ServerKeyId is null && !AllowKeyless) return ListingStatus.CommunityOff;
            return ListingStatus.Unverified;
        }

        // everything that changes who owns the listings at an address, or hands out tickets for one, takes this
        // first, inside its transaction, so they happen one at a time
        public async Task LockAddress(string address)
        {
            var lockKey = $"server-browser:{address}";
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({lockKey}, 0))");
        }

        enum Owner
        {
            // no live owner: the caller may take it
            None,
            Caller,
            Other,
        }

        sealed record Found(ServerListing Row, bool KeyActive);

        async Task<Found?> Find(string address, int gamePort, DateTime now, bool track)
        {
            var query = db.ServerListings.Where(l => l.Address == address && l.GamePort == gamePort);
            var row = await (track ? query : query.AsNoTracking()).FirstOrDefaultAsync();
            if (row is null) return null;
            var keyActive = row.ServerKeyId is long id
                && await db.ServerKeys.AnyAsync(k => k.Id == id && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now));
            return new Found(row, keyActive);
        }

        // a listing has a live owner while it keeps heartbeating (and, if official, while its key is good). a
        // server key takes over a live community listing at its address and port, but never another key's, and
        // a keyless caller only ever gets its own (by token) back
        static Owner OwnerOf(Found? found, long? keyId, byte[]? tokenHash, DateTime now)
        {
            if (found is null) return Owner.None;
            var row = found.Row;
            var live = row.LastHeartbeatAt > now - ListingTtl && (row.ServerKeyId is null || found.KeyActive);
            if (!live) return Owner.None;

            if (keyId is not null)
            {
                if (row.ServerKeyId == keyId) return Owner.Caller;
                return row.ServerKeyId is null ? Owner.None : Owner.Other;
            }

            if (row.ServerKeyId is not null) return Owner.Other;
            return tokenHash is not null && row.OwnerTokenSha256 is not null
                && CryptographicOperations.FixedTimeEquals(row.OwnerTokenSha256, tokenHash)
                ? Owner.Caller
                : Owner.Other;
        }

        // live community listings at this address, apart from the one at this game port
        Task<int> KeylessCount(string address, int gamePort, DateTime now)
        {
            var liveSince = now - ListingTtl;
            return db.ServerListings.CountAsync(l =>
                l.Address == address && l.GamePort != gamePort && l.ServerKeyId == null && l.LastHeartbeatAt > liveSince);
        }
    }
}
