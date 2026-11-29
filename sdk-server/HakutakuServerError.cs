#nullable enable

namespace Hakutaku
{
    // The server SDK's own public error types. The client SDK's HakutakuError is compiled in here as
    // internal (see HakutakuError.cs), so these are what a game server sees, and their names start
    // with HakutakuServer so a project that references both SDKs never has two types of one name.

    // What went wrong, chosen so the game's authenticator can make its one decision:
    //   InvalidSessionTicket       turn the player away
    //   IsHakutakuUnavailable      Hakutaku is down or slow: let them join offline
    //   anything else              a bug or a setup problem on the game server's side
    public enum HakutakuServerErrorCode
    {
        Unknown = 0,
        // The player's session ticket or join ticket is unknown, revoked, expired, already used or for another
        // server. The player isn't who they say.
        InvalidSessionTicket,
        // This game server's own key was refused: unknown, revoked or expired. A setup problem, not
        // the player's fault, so don't turn players away for it.
        ServerKeyRejected,
        // No server key was given to the constructor, so nothing was sent.
        MissingServerKey,
        // The request was sent but no answer came in time.
        Timeout,
        // No response at all: Hakutaku is down, DNS, TLS, or a malformed server URL.
        ConnectionError,
        // 500
        InternalServerError,
        // 502, 503, 504
        ServiceUnavailable,
        // 400, or a call that was refused here before sending (an empty player id, say)
        InvalidParams,
        // 404: no such player, or a route that doesn't exist
        NotFound,
        // 429
        TooManyRequests,
        // A success status whose body wasn't the JSON the SDK expected.
        JsonParseError,

        // ---- The server browser (new members go last, so the numbers above never change)

        // 422: Hakutaku pinged the query port at the address it saw and got no pong. Forward the query
        // port (UDP) and run HakutakuServerQueryResponder on it.
        QueryPortUnreachable,
        // 409: another server owns this listing (address and game port): a different server key, or a
        // community listing whose token this server doesn't have. A restarted community server gets this
        // until its old listing expires, at most 90 seconds.
        ListingOwned,
        // 403: community (keyless) listings are switched off on this Hakutaku.
        KeylessListingDisabled,
        // 400: the call came from a loopback, private or link-local address, which players can't reach.
        AddressNotPublic,
        // 404 from RedeemJoinTicket: Hakutaku has no listing of this server's at its address and game port
        // (never listed, expired, or removed), or a HakutakuServerListing hasn't had a heartbeat through yet.
        // A setup problem on this server, not the player's fault: don't treat it as a bad ticket.
        NotListed,
    }

    public class HakutakuServerError
    {
        // The route that was called, e.g. "/api/server/sessions/validate".
        public string ApiEndpoint = "";
        // 0 when no request was sent or no response came back.
        public int HttpCode;
        public string HttpStatus = "";
        public HakutakuServerErrorCode Error;
        public string ErrorMessage = "";

        // True when Hakutaku couldn't answer: a timeout, no connection, or any 5xx. A game lets the
        // player in offline on these, and turns them away only on InvalidSessionTicket.
        public bool IsHakutakuUnavailable =>
            Error == HakutakuServerErrorCode.Timeout
            || Error == HakutakuServerErrorCode.ConnectionError
            || HttpCode >= 500;

        public string GenerateErrorReport() =>
            HttpCode == 0
                ? ApiEndpoint + ": " + ErrorMessage + " (" + Error + ")"
                : ApiEndpoint + ": " + ErrorMessage + " (HTTP " + HttpCode + " " + HttpStatus + ")";
    }

    // Every call returns one of these instead of throwing, like the client SDK.
    // Exactly one of Result and Error is set.
    public class HakutakuServerResult<T> where T : class
    {
        public T? Result;
        public HakutakuServerError? Error;
    }
}
