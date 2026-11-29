/*!************************************************************************
\file   Heartbeat.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the server browser's heartbeat route, mapped
        twice: POST /api/server/browser/heartbeat (with a server key, an
        official listing) and POST /api/browser/heartbeat (public, a
        community listing). Each heartbeat sends everything the server says
        about itself and replaces what was there. The address is always the
        one the request came from. A community listing gets a listingToken
        on its first heartbeat and has to send it on every later one.

        Mapped in BrowserRoutes.cs and GameServerRoutes.cs. Checks the body
        with ServerBrowserRules and does the work in ServerBrowserService.
**************************************************************************/
using server.Auth;
using server.Constants;
using server.Services;

namespace server.Endpoints.Browser
{
    public record ServerHeartbeatRequest(
        int? GamePort, int? QueryPort, string? Name, string? Map, string? Mode, string? Version,
        int? Players, int? MaxPlayers, bool? HasPassword, List<string>? Tags, string? ListingToken);

    public static class Heartbeat
    {
        // the "code" on each refusal, for the sdk to tell them apart without reading the message
        internal const string CodeKeylessDisabled = "keyless_disabled";
        internal const string CodeAddressNotPublic = "address_not_public";
        internal const string CodeListingOwned = "listing_owned";
        internal const string CodeTooManyListings = "too_many_listings";
        internal const string CodeQueryUnreachable = "query_unreachable";
        internal const string CodeProbeBusy = "probe_busy";

        // answers { id, address, official, listingToken, heartbeatSeconds, queryReachable }. listingToken is
        // only there the one time a community listing is made; keep it and send it back on every heartbeat
        public static async Task<IResult> Handle(ServerBrowserService browser, HttpContext http, ServerHeartbeatRequest request)
        {
            if (!ServerBrowserRules.TryReadInfo(request.GamePort, request.QueryPort, request.Name, request.Map, request.Mode,
                    request.Version, request.Players, request.MaxPlayers, request.HasPassword, request.Tags, out var info))
                return Results.BadRequest(new { error = ErrorMessages.ListingInvalid });

            var caller = http.Connection.RemoteIpAddress;
            if (caller is null)
                return Refuse(StatusCodes.Status400BadRequest, ErrorMessages.AddressNotPublic, CodeAddressNotPublic, null);

            // only the key filter on the /api/server group puts a key id here, so a public call is always keyless
            var keyId = http.Items[ServerKeyGuards.ItemKey] as long?;
            var token = ReadToken(request.ListingToken);

            var result = await browser.Heartbeat(caller, keyId, info!, token);
            return result.Refusal switch
            {
                HeartbeatRefusal.None => Results.Ok(new
                {
                    id = result.Listing!.Id,
                    address = result.Address,
                    official = result.Listing.ServerKeyId is not null,
                    listingToken = result.NewToken,
                    heartbeatSeconds = (int)ServerBrowserService.HeartbeatInterval.TotalSeconds,
                    queryReachable = result.QueryReachable,
                }),
                HeartbeatRefusal.KeylessDisabled => Refuse(StatusCodes.Status403Forbidden, ErrorMessages.KeylessDisabled, CodeKeylessDisabled, result.Address),
                HeartbeatRefusal.AddressNotPublic => Refuse(StatusCodes.Status400BadRequest, ErrorMessages.AddressNotPublic, CodeAddressNotPublic, result.Address),
                HeartbeatRefusal.ListingOwned => Refuse(StatusCodes.Status409Conflict, ErrorMessages.ListingOwned, CodeListingOwned, result.Address),
                HeartbeatRefusal.TooManyListings => Refuse(StatusCodes.Status429TooManyRequests, ErrorMessages.TooManyListings, CodeTooManyListings, result.Address),
                HeartbeatRefusal.QueryUnreachable => Refuse(StatusCodes.Status422UnprocessableEntity, ErrorMessages.QueryUnreachable, CodeQueryUnreachable, result.Address),
                _ => Refuse(StatusCodes.Status503ServiceUnavailable, ErrorMessages.ProbeBusy, CodeProbeBusy, result.Address),
            };
        }

        // every refusal says which address hakutaku saw, so a server that can't get listed can tell whether
        // it's being seen from the address it expected
        internal static IResult Refuse(int status, string error, string code, string? address) =>
            Results.Json(new { error, code, address }, statusCode: status);

        // a token that's empty or far too long to be one is the same as none
        internal static string? ReadToken(string? token)
        {
            var trimmed = token?.Trim();
            return trimmed is { Length: > 0 and <= Limits.ListingTokenMaxLength } ? trimmed : null;
        }
    }
}
