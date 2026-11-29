/*!************************************************************************
\file   ListServerListings.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   30th November 2026
\brief  This file defines the GET /api/admin/server-listings route, which
        gives the admin UI's Game servers page every server browser
        listing, hidden ones too, with whether players see it and if not
        why, the name of an official listing's key, and how many join
        tickets are waiting on it. It also sends the browser's settings and
        timings, so the page can say how long a listing has left.

        Mapped in AdminRoutes.cs with RequireAdmin, so any signed-in admin
        can read it. The rows come from ServerBrowserService.AdminView.
        Read only: a removed listing would be back on its next heartbeat.
**************************************************************************/
using System.Text.Json;
using server.Services;

namespace server.Endpoints.Admin
{
    public static class ListServerListings
    {
        // get /api/admin/server-listings. status is camelCase, like the rest of the json: visible, stale,
        // keyRevoked, communityOff or unverified. the listing token is never sent, only its hash is kept
        public static async Task<IResult> Handle(ServerBrowserService browser)
        {
            var view = await browser.AdminView();
            return Results.Ok(new
            {
                generatedAt = view.GeneratedAt,
                settings = new
                {
                    verifyQueryPort = browser.VerifyQueryPort,
                    allowKeyless = browser.AllowKeyless,
                    allowPrivateAddresses = browser.AllowPrivateAddresses,
                },
                timings = new
                {
                    heartbeatSeconds = (int)ServerBrowserService.HeartbeatInterval.TotalSeconds,
                    listingTtlSeconds = (int)ServerBrowserService.ListingTtl.TotalSeconds,
                    reverifyAfterSeconds = (int)ServerBrowserService.ReverifyAfter.TotalSeconds,
                    verifiedTtlSeconds = (int)ServerBrowserService.VerifiedTtl.TotalSeconds,
                    deleteAfterSeconds = (int)ServerBrowserService.DeleteAfter.TotalSeconds,
                },
                joinTickets = new
                {
                    pending = view.PendingTickets,
                    anyOfficialServer = view.PendingAnyOfficialTickets,
                },
                listings = view.Listings.Select(l => new
                {
                    id = l.Row.Id,
                    address = l.Row.Address,
                    gamePort = l.Row.GamePort,
                    queryPort = l.Row.QueryPort,
                    official = l.Row.ServerKeyId is not null,
                    serverKeyId = l.Row.ServerKeyId,
                    serverKeyName = l.KeyName,
                    name = l.Row.Name,
                    map = l.Row.Map,
                    mode = l.Row.Mode,
                    version = l.Row.Version,
                    players = l.Row.Players,
                    maxPlayers = l.Row.MaxPlayers,
                    hasPassword = l.Row.HasPassword,
                    tags = l.Row.Tags,
                    createdAt = l.Row.CreatedAt,
                    lastHeartbeatAt = l.Row.LastHeartbeatAt,
                    lastVerifiedAt = l.Row.LastVerifiedAt,
                    status = JsonNamingPolicy.CamelCase.ConvertName(l.Status.ToString()),
                    pendingJoinTickets = l.PendingTickets,
                }),
            });
        }
    }
}
