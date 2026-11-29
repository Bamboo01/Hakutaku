/*!************************************************************************
\file   BrowserRoutes.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines MapBrowserRoutes, which maps the server browser's
        public routes under /api/browser: the keyless (community) heartbeat
        and remove, the server list players read, and join tickets (a
        player getting one, a community server redeeming one). The keyed
        heartbeat, remove and redeem are in GameServerRoutes.cs, behind the
        server key, and share these handlers.

        Called from Program.cs. Caddy publishes /api/browser/*. Policy names
        come from RateLimits.cs.
**************************************************************************/
using server.Constants;

namespace server.Endpoints.Browser
{
    public static class BrowserRoutes
    {
        // the heartbeat and remove need no key here, which is what makes a listing "community". the list
        // checks the player token itself, like display-name does
        public static void MapBrowserRoutes(this IEndpointRouteBuilder app)
        {
            var group = app.MapGroup("/api/browser");

            group.MapPost("/heartbeat", Heartbeat.Handle).RequireRateLimiting(RateLimits.ServerBrowser);
            group.MapPost("/remove", RemoveListing.Handle).RequireRateLimiting(RateLimits.ServerBrowser);

            group.MapGet("/servers", ListServers.Handle).RequireRateLimiting(RateLimits.ServerList);

            // join tickets: a player gets one (with their token) and a community server redeems it (with its
            // listing token). a keyed server redeems at /api/server/browser/join/redeem
            group.MapPost("/join", GetJoinTicket.Handle).RequireRateLimiting(RateLimits.JoinTicketIssue);
            group.MapPost("/join/redeem", RedeemJoinTicket.Handle).RequireRateLimiting(RateLimits.JoinTicketRedeem);
        }
    }
}
