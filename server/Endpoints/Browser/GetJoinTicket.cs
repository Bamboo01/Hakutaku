/*!************************************************************************
\file   GetJoinTicket.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   29th November 2026
\brief  This file defines POST /api/browser/join, where a player gets a
        join ticket just before connecting to a game server. The player
        gives the server that ticket, never their session token. It needs
        the player's session token, and is limited per IP and then per
        player.

        Mapped in BrowserRoutes.cs. Does the work in JoinTicketService.
**************************************************************************/
using server.Constants;
using server.Services;

namespace server.Endpoints.Browser
{
    // exactly one of: listingId; address and gamePort; anyOfficialServer = true
    public record JoinTicketRequest(long? ListingId, string? Address, int? GamePort, bool? AnyOfficialServer);

    public static class GetJoinTicket
    {
        // the listing is gone, stale or hidden: the client refreshes its list
        internal const string CodeNotJoinable = "not_joinable";

        // answers { joinTicket, expiresAt }. the ticket works once, for two minutes, and only on that server
        // (or, for anyOfficialServer, on any server with a server key)
        public static async Task<IResult> Handle(JoinTicketService tickets, PlayerSessionService sessions, JoinTicketLimiter limiter, HttpContext http, JoinTicketRequest request)
        {
            var session = await sessions.FindSessionBySession(http);
            if (session is null)
                return Results.Json(new { error = ErrorMessages.NotLoggedIn }, statusCode: StatusCodes.Status401Unauthorized);

            // counted once the token is checked, so a room behind one ip doesn't share one allowance
            if (!limiter.TryTake(session.Value.Player.Id))
                return Results.Json(new { error = ErrorMessages.JoinTicketsRateLimited }, statusCode: StatusCodes.Status429TooManyRequests);

            var byId = request.ListingId is not null;
            var byAddress = request.Address is not null || request.GamePort is not null;
            var official = request.AnyOfficialServer == true;
            if ((byId ? 1 : 0) + (byAddress ? 1 : 0) + (official ? 1 : 0) != 1)
                return Results.BadRequest(new { error = ErrorMessages.JoinTargetInvalid });
            if (byAddress && (string.IsNullOrWhiteSpace(request.Address) || request.Address.Length > 64 || !ServerBrowserRules.IsPort(request.GamePort)))
                return Results.BadRequest(new { error = ErrorMessages.JoinTargetInvalid });

            var issued = await tickets.Issue(session.Value.SessionId, request.ListingId, request.Address?.Trim(), request.GamePort);
            if (issued is null)
                return Results.Json(new { error = ErrorMessages.NotJoinable, code = CodeNotJoinable }, statusCode: StatusCodes.Status404NotFound);

            return Results.Ok(new { joinTicket = issued.Ticket, expiresAt = issued.ExpiresAt });
        }
    }
}
