/*!************************************************************************
\file   GameServerRoutes.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   31st October 2026
\brief  This file defines MapGameServerRoutes, which maps the /api/server
        routes that a game server calls. The server key check is on the
        whole group, so every route added here needs a valid key without
        anyone having to remember it.

        Called from Program.cs. Uses RequireServerKey from
        ServerKeyGuards.cs. Caddy makes /api/server/* public.
**************************************************************************/
using server.Auth;
using server.Constants;
using server.Endpoints.Browser;

namespace server.Endpoints.GameServer
{
    public static class GameServerRoutes
    {
        // only file that knows the urls and who can call them, one line per route. the key check goes on
        // the whole group, so a route added later can't be left open by mistake. these are for the game
        // server only. caddy makes /api/server/* public, since the game server calls in over the internet,
        // so this group-wide key check is the only thing protecting them
        public static void MapGameServerRoutes(this IEndpointRouteBuilder app)
        {
            var group = app.MapGroup("/api/server").RequireServerKey();

            group.MapGet("/ping", Ping.Handle);

            group.MapPost("/sessions/validate", ValidateSession.Handle);

            group.MapGet("/players/{id}/data", GetPlayerData.Handle);
            group.MapPost("/players/{id}/data", UpdatePlayerData.Handle);

            // telemetry in bulk, from the c++ ingestion service (ingest/)
            group.MapPost("/events/batch", CreateEventBatch.Handle);

            // the server browser, for a server with a key: its listing is "official". the same handlers as the
            // public keyless routes in Endpoints/Browser, which see the key id the filter leaves on the request
            group.MapPost("/browser/heartbeat", Heartbeat.Handle).RequireRateLimiting(RateLimits.ServerBrowser);
            group.MapPost("/browser/remove", RemoveListing.Handle).RequireRateLimiting(RateLimits.ServerBrowser);
            // a join ticket, for an official server. no per-ip limit, like sessions/validate: the key is the gate,
            // and sharing a bucket with the public community redeem would let junk sent there starve this
            group.MapPost("/browser/join/redeem", RedeemJoinTicket.Handle);
        }
    }
}
