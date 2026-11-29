/*!************************************************************************
\file   RemoveListing.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the server browser's remove route, mapped twice
        like the heartbeat: POST /api/server/browser/remove (server key)
        and POST /api/browser/remove (public, with the listing token). A
        game server calls it as it shuts down, so players stop seeing it at
        once instead of 90 seconds later. It only ever removes the caller's
        own listing at the address the request came from.

        Mapped in BrowserRoutes.cs and GameServerRoutes.cs. Does the work in
        ServerBrowserService.
**************************************************************************/
using server.Auth;
using server.Constants;
using server.Services;

namespace server.Endpoints.Browser
{
    public record RemoveListingRequest(int? GamePort, string? ListingToken);

    public static class RemoveListing
    {
        // answers { removed: true }, 404 if there's no listing there, 409 if it isn't the caller's
        public static async Task<IResult> Handle(ServerBrowserService browser, HttpContext http, RemoveListingRequest request)
        {
            if (!ServerBrowserRules.IsPort(request.GamePort))
                return Results.BadRequest(new { error = ErrorMessages.ListingInvalid });

            var caller = http.Connection.RemoteIpAddress;
            if (caller is null)
                return Heartbeat.Refuse(StatusCodes.Status400BadRequest, ErrorMessages.AddressNotPublic, Heartbeat.CodeAddressNotPublic, null);

            var keyId = http.Items[ServerKeyGuards.ItemKey] as long?;

            return await browser.Remove(caller, keyId, request.GamePort!.Value, Heartbeat.ReadToken(request.ListingToken)) switch
            {
                RemoveOutcome.Removed => Results.Ok(new { removed = true }),
                RemoveOutcome.NotFound => Results.NotFound(new { error = ErrorMessages.NoSuchListing }),
                RemoveOutcome.AddressNotPublic => Heartbeat.Refuse(StatusCodes.Status400BadRequest, ErrorMessages.AddressNotPublic, Heartbeat.CodeAddressNotPublic, null),
                _ => Heartbeat.Refuse(StatusCodes.Status409Conflict, ErrorMessages.ListingOwned, Heartbeat.CodeListingOwned, null),
            };
        }
    }
}
