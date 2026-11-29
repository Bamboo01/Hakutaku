/*!************************************************************************
\file   JoinTicket.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   29th November 2026
\brief  This file defines the JoinTicket model: what a player hands a game
        server when joining, instead of their 30-day session token. It
        belongs to one session and one listing (or, with no listing, any
        official server), lasts two minutes and is deleted when it is
        redeemed, so it works once. Only its SHA-256 is stored.

        Table mapped in Db.cs. Written and redeemed by JoinTicketService.
**************************************************************************/
namespace server.Models
{
    public class JoinTicket
    {
        // sha-256 of the ticket, which is the key: the ticket itself is only ever shown to the player
        public byte[] TicketSha256 { get; set; } = [];

        // the session that asked for it. the player is found through it, and a revoked session (a password
        // reset, say) makes its tickets worthless at once
        public long SessionId { get; set; }

        // the listing whose owner may redeem it. null: any server with an active server key may, for an
        // official server that isn't in the list (direct connect, matchmaking)
        public long? ListingId { get; set; }

        public DateTime ExpiresAt { get; set; }
    }
}
