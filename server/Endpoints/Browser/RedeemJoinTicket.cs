/*!************************************************************************
\file   RedeemJoinTicket.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   29th November 2026
\brief  This file defines the route a game server trades a player's join
        ticket at, for who the player is. Mapped twice, like the heartbeat:
        POST /api/server/browser/join/redeem (with a server key) and
        POST /api/browser/join/redeem (public, a community server, with its
        listing token). A ticket works once, so a lost answer means the
        player rejoins with a new one; never retry a redeem.

        Mapped in BrowserRoutes.cs and GameServerRoutes.cs. Does the work in
        JoinTicketService.
**************************************************************************/
using server.Auth;
using server.Constants;
using server.Endpoints.GameServer;
using server.Services;

namespace server.Endpoints.Browser
{
    // gamePort is the caller's listing. a keyed server that isn't listed leaves it out, and then only
    // redeems tickets asked for with anyOfficialServer
    public record RedeemJoinTicketRequest(string? JoinTicket, int? GamePort, string? ListingToken);

    public static class RedeemJoinTicket
    {
        // the caller has no listing of its own at this address and game port
        internal const string CodeNotListed = "not_listed";

        // answers { playerId, displayName }. every problem with the ticket is the same 401 with code
        // invalid_ticket (as sessions/validate answers), so a player can't learn anything by trying tickets.
        // a problem with the server's own listing comes first and has its own answer, so a server whose
        // listing went away doesn't turn every player away as a cheat
        public static async Task<IResult> Handle(JoinTicketService tickets, HttpContext http, RedeemJoinTicketRequest request)
        {
            var keyId = http.Items[ServerKeyGuards.ItemKey] as long?;
            if (request.GamePort is not null && !ServerBrowserRules.IsPort(request.GamePort))
                return Results.BadRequest(new { error = ErrorMessages.ListingInvalid });
            // a community server can only redeem tickets for its own listing, so it has to say which
            if (keyId is null && request.GamePort is null)
                return Results.BadRequest(new { error = ErrorMessages.ListingInvalid });

            var caller = http.Connection.RemoteIpAddress;
            if (caller is null)
                return Heartbeat.Refuse(StatusCodes.Status400BadRequest, ErrorMessages.AddressNotPublic, Heartbeat.CodeAddressNotPublic, null);

            var result = await tickets.Redeem(caller, keyId, request.GamePort, Heartbeat.ReadToken(request.ListingToken), request.JoinTicket);
            return result.Outcome switch
            {
                RedeemOutcome.Redeemed => Results.Ok(new { playerId = result.PlayerId, displayName = result.DisplayName }),
                RedeemOutcome.InvalidTicket => Results.Json(new { error = ErrorMessages.JoinTicketInvalid, code = ValidateSession.InvalidTicketCode }, statusCode: StatusCodes.Status401Unauthorized),
                RedeemOutcome.NotListed => Heartbeat.Refuse(StatusCodes.Status404NotFound, ErrorMessages.NotListed, CodeNotListed, null),
                RedeemOutcome.ListingOwned => Heartbeat.Refuse(StatusCodes.Status409Conflict, ErrorMessages.ListingOwned, Heartbeat.CodeListingOwned, null),
                RedeemOutcome.AddressNotPublic => Heartbeat.Refuse(StatusCodes.Status400BadRequest, ErrorMessages.AddressNotPublic, Heartbeat.CodeAddressNotPublic, null),
                _ => Heartbeat.Refuse(StatusCodes.Status403Forbidden, ErrorMessages.KeylessDisabled, Heartbeat.CodeKeylessDisabled, null),
            };
        }
    }
}
