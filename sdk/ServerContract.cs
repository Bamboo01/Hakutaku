#nullable enable

using System;
using System.Collections.Generic;

namespace Hakutaku
{
    // The server's routes and JSON shapes, kept in one place. The public models in
    // ClientModels.cs are the SDK's own PlayFab-style types and are mapped from these,
    // so a server-side change (the planned /api/players -> /api/player rename, say) is
    // an edit here and not a breaking change for every game using the SDK.
    static class Routes
    {
        public const string Register = "/api/players/register";
        public const string LoginDevice = "/api/players/login/device";
        public const string LoginEmail = "/api/players/login/email";
        public const string LinkEmail = "/api/players/link/email";
        public const string DisplayName = "/api/players/display-name";
        public const string VerifyEmail = "/api/players/email/verify";
        public const string ResendEmail = "/api/players/email/resend";
        public const string ForgotPassword = "/api/players/password/forgot";
        public const string ResetPassword = "/api/players/password/reset";
        public const string Events = "/api/events";
        public const string Characters = "/api/characters";

        // The game server's routes, called by the server SDK (sdk-server/), which compiles this file in
        // too. They need a server key, never a session.
        public const string ValidateSession = "/api/server/sessions/validate";
        public static string PlayerData(string playerId, string tier) =>
            "/api/server/players/" + Uri.EscapeDataString(playerId) + "/data?tier=" + tier;

        // The server browser. The list needs a player session. A heartbeat or remove with a server key goes
        // to the /api/server ones (an official listing), one without a key to the public ones (community).
        public const string ServerList = "/api/browser/servers";
        public const string HeartbeatKeyed = "/api/server/browser/heartbeat";
        public const string HeartbeatKeyless = "/api/browser/heartbeat";
        public const string RemoveKeyed = "/api/server/browser/remove";
        public const string RemoveKeyless = "/api/browser/remove";

        // Join tickets: a player gets one (with their session) just before connecting, and the game server
        // redeems it, with its key or, for a community server, with its listing token.
        public const string JoinTicket = "/api/browser/join";
        public const string RedeemKeyed = "/api/server/browser/join/redeem";
        public const string RedeemKeyless = "/api/browser/join/redeem";
    }

    // What a join ticket looks like, so the server SDK can turn away junk without a call. It's the prefix and
    // 32 random bytes as base64url (47 characters); the server allows up to 128.
    static class JoinTickets
    {
        public const string Prefix = "hkj_";
        public const int MaxLength = 128;

        public static bool LooksValid(string? ticket) =>
            ticket != null && ticket.Length <= MaxLength && ticket.StartsWith(Prefix, StringComparison.Ordinal);
    }

    // The code the validate route sends with a 401 for a bad ticket. A 401 without it means the
    // server key itself was refused.
    static class ServerCodes
    {
        public const string InvalidTicket = "invalid_ticket";

        // The server browser's refusals (server/Endpoints/Browser/Heartbeat.cs).
        public const string QueryUnreachable = "query_unreachable";
        public const string ListingOwned = "listing_owned";
        public const string KeylessDisabled = "keyless_disabled";
        public const string AddressNotPublic = "address_not_public";
        public const string TooManyListings = "too_many_listings";
        public const string ProbeBusy = "probe_busy";

        // Join tickets: the listing a client asked for isn't in the list any more (GetJoinTicket), and the game
        // server has no listing of its own at its address and game port (redeem).
        public const string NotJoinable = "not_joinable";
        public const string NotListed = "not_listed";
    }

    // What register and both logins answer with. DeviceToken comes only from register.
    class SessionWire
    {
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public string? DeviceToken { get; set; }
        public string? Token { get; set; }
        public DateTime ExpiresAt { get; set; }
    }

    class LinkEmailWire
    {
        public string? Email { get; set; }
        public bool Verified { get; set; }
        public bool VerificationSent { get; set; }
    }

    class DisplayNameWire
    {
        public string? DisplayName { get; set; }
    }

    class VerifiedWire
    {
        public bool Verified { get; set; }
        public bool DeviceTokenRemoved { get; set; }
    }

    class SentWire
    {
        public bool Sent { get; set; }
    }

    class OkWire
    {
        public bool Ok { get; set; }
    }

    // POST /api/events echoes the whole stored row; only the id is of use.
    class EventWire
    {
        public string? Id { get; set; }
    }

    class CharacterWire
    {
        public string? Id { get; set; }
        public string? PlayerId { get; set; }
        public string? Name { get; set; }
    }

    // ---- The game server's routes (server SDK only)

    class ValidateSessionWire
    {
        public string? PlayerId { get; set; }
        public string? DisplayName { get; set; }
    }

    class PlayerDataWire
    {
        public Dictionary<string, string>? Data { get; set; }
    }

    class PlayerDataUpdatedWire
    {
        public int Updated { get; set; }
    }

    // ---- The server browser

    class ServerListWire
    {
        public List<ServerListingWire>? Servers { get; set; }
    }

    class ServerListingWire
    {
        public string? Id { get; set; }
        public string? Address { get; set; }
        public int GamePort { get; set; }
        public int QueryPort { get; set; }
        public string? Name { get; set; }
        public string? Map { get; set; }
        public string? Mode { get; set; }
        public string? Version { get; set; }
        public int Players { get; set; }
        public int MaxPlayers { get; set; }
        public bool HasPassword { get; set; }
        public List<string>? Tags { get; set; }
        public bool Official { get; set; }
        public DateTime LastHeartbeatAt { get; set; }
    }

    class HeartbeatWire
    {
        public string? Id { get; set; }
        public string? Address { get; set; }
        public bool Official { get; set; }
        public string? ListingToken { get; set; }
        public int HeartbeatSeconds { get; set; }
        public bool QueryReachable { get; set; }
    }

    class RemovedWire
    {
        public bool Removed { get; set; }
    }

    class JoinTicketWire
    {
        public string? JoinTicket { get; set; }
        public DateTime ExpiresAt { get; set; }
    }
}
