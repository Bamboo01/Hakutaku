/*!************************************************************************
\file   ListServers.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines GET /api/browser/servers, the server list a game
        client shows. It needs a player session token. It answers with
        what each server last said about itself; the client then pings each
        one over UDP (HKQ) for its latency and a live player count.

        Mapped in BrowserRoutes.cs. Uses PlayerSessionService to check the
        caller and ServerBrowserService for the rows.
**************************************************************************/
using server.Constants;
using server.Services;

namespace server.Endpoints.Browser
{
    public static class ListServers
    {
        // get /api/browser/servers?version=1.2&official=true: both optional. up to 500 servers, official first,
        // then the fullest. filtering by map, players and so on is left to the client
        public static async Task<IResult> Handle(ServerBrowserService browser, PlayerSessionService sessions, HttpContext http, string? version, bool? official)
        {
            if (await sessions.FindBySession(http) is null)
                return Results.Json(new { error = ErrorMessages.NotLoggedIn }, statusCode: StatusCodes.Status401Unauthorized);

            var rows = await browser.List(version, official);
            return Results.Ok(new
            {
                servers = rows.Select(l => new
                {
                    id = l.Id,
                    address = l.Address,
                    gamePort = l.GamePort,
                    queryPort = l.QueryPort,
                    name = l.Name,
                    map = l.Map,
                    mode = l.Mode,
                    version = l.Version,
                    players = l.Players,
                    maxPlayers = l.MaxPlayers,
                    hasPassword = l.HasPassword,
                    tags = l.Tags,
                    official = l.ServerKeyId is not null,
                    lastHeartbeatAt = l.LastHeartbeatAt,
                }),
            });
        }
    }
}
