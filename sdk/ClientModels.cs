#nullable enable

using System;
using System.Collections.Generic;

// Request and result types for HakutakuClientAPI. They are named after their PlayFab
// counterparts wherever one exists, and every call takes a request object even when it
// has no fields, also like PlayFab, so fields can be added later without breaking callers.
namespace Hakutaku.ClientModels
{
    // POST /api/players/register. Makes a new guest player every time, and the result's
    // DeviceToken is that guest's credential: store it, and sign in with
    // LoginWithDeviceToken on later launches.
    public class RegisterGuestRequest
    {
        // An identifier of the hardware, such as Unity's SystemInfo.deviceUniqueIdentifier.
        // Required, but recorded only for support and abuse tracking: it isn't secret, so
        // the server never signs anyone in with it. 1-254 characters.
        public string? HardwareId;
        // Optional: 3-25 characters, and not unique. UpdateUserTitleDisplayName changes it.
        public string? DisplayName;
    }

    // POST /api/players/login/device. Never creates a player: an unknown token fails with
    // NotAuthenticated, and the game should offer "new game" or "I have an account".
    public class LoginWithDeviceTokenRequest
    {
        public string? DeviceToken;
    }

    // POST /api/players/login/email. Needs an email linked with LinkEmailAddress and then
    // verified with VerifyEmail: an unverified one fails with NotAuthorized (403), while a
    // wrong password or unknown email fails with NotAuthenticated (401).
    public class LoginWithEmailAddressRequest
    {
        public string? Email;
        public string? Password;
    }

    public class LoginResult
    {
        public string PlayerId = "";
        // Null until the player has one.
        public string? DisplayName;
        // The player's session: it signs every call as this player for 30 days. Never send it to a game
        // server; give the server a join ticket instead (GetJoinTicket).
        public string SessionTicket = "";
        public DateTime SessionExpiration;
        // Only from RegisterGuest, and only that once: the server keeps just its hash. Store
        // it like a password, e.g. in the iOS Keychain or Android Keystore.
        public string? DeviceToken;
    }

    // POST /api/players/display-name. Sets or replaces the name the game shows for this
    // player: 3-25 characters, no control characters, and not unique, so it is a label
    // and must never be used to identify anyone.
    public class UpdateUserTitleDisplayNameRequest
    {
        public string? DisplayName;
    }

    public class UpdateUserTitleDisplayNameResult
    {
        // As stored, i.e. trimmed.
        public string DisplayName = "";
    }

    // POST /api/players/link/email, PlayFab's AddUsernamePassword. Adds an email and
    // password to a guest. The server mails a 6-digit code to prove the address, which
    // VerifyEmail redeems; the device token keeps working until then.
    public class LinkEmailAddressRequest
    {
        public string? Email;
        // 8-256 characters.
        public string? Password;
    }

    public class LinkEmailAddressResult
    {
        public string Email = "";
        public bool Verified;
        // False if the mail couldn't be sent; ResendVerificationEmail asks for another.
        public bool VerificationSent;
    }

    // POST /api/players/email/verify
    public class VerifyEmailRequest
    {
        public string? Code;
    }

    public class VerifyEmailResult
    {
        public bool Verified;
        // True when verifying deleted the player's device token on the server. Delete the
        // stored copy too; from now on the player signs in by email. The current session
        // keeps working.
        public bool DeviceTokenRemoved;
    }

    // POST /api/players/email/resend. At most one code a minute per player.
    public class ResendVerificationEmailRequest
    {
    }

    public class ResendVerificationEmailResult
    {
        public bool Sent;
    }

    // POST /api/players/password/forgot. Only a verified email gets a code, but the
    // answer is the same either way so it can't be used to look up accounts.
    public class SendAccountRecoveryEmailRequest
    {
        public string? Email;
    }

    public class SendAccountRecoveryEmailResult
    {
    }

    // POST /api/players/password/reset. Revokes every session the player has, including
    // the one this client holds, so log in again afterwards.
    public class ResetPasswordRequest
    {
        public string? Email;
        public string? Code;
        // 8-256 characters.
        public string? NewPassword;
    }

    public class ResetPasswordResult
    {
    }

    // POST /api/events. The server stores Body as a JSON string and stamps its own
    // timestamp, so there is no Timestamp field to set.
    public class WriteClientPlayerEventRequest
    {
        public string? EventName;
        public Dictionary<string, object>? Body;
    }

    public class WriteEventResponse
    {
        public string EventId = "";
    }

    // GET /api/characters
    public class ListUsersCharactersRequest
    {
    }

    public class ListUsersCharactersResult
    {
        public List<CharacterResult> Characters = new List<CharacterResult>();
    }

    public class CharacterResult
    {
        public string CharacterId = "";
        public string CharacterName = "";
    }

    // POST /api/characters. PlayFab's version takes a catalog ItemId; Hakutaku has no
    // catalog, so a name is all a character needs.
    public class GrantCharacterToUserRequest
    {
        public string? CharacterName;
    }

    public class GrantCharacterToUserResult
    {
        public string CharacterId = "";
    }

    // ---- Server browser

    // GET /api/browser/servers. Needs a session. Up to 500 servers, official ones (listed with a server key)
    // first, then the fullest. Filter by map, players and so on yourself; then PingServers for latency.
    public class GetServerListRequest
    {
        // Only servers reporting exactly this version, e.g. Application.version. Null or empty means any.
        public string? Version;
        // Only servers listed with a server key, leaving out community (keyless) ones.
        public bool OfficialOnly;
    }

    public class GetServerListResult
    {
        public List<ServerListing> Servers = new List<ServerListing>();
    }

    // One server, as it last described itself to Hakutaku (at most 90 seconds ago). Players connect to
    // Address:GamePort, and PingServer asks Address:QueryPort for the latency and a live player count.
    public class ServerListing
    {
        public string ListingId = "";
        // The IP Hakutaku saw the server's heartbeat come from, never one the server claimed.
        public string Address = "";
        public int GamePort;
        public int QueryPort;
        public string Name = "";
        public string Map = "";
        public string Mode = "";
        public string Version = "";
        public int Players;
        public int MaxPlayers;
        public bool HasPassword;
        public List<string> Tags = new List<string>();
        // Listed with a server key, so run by whoever holds that key (the game's own team). False for a
        // community server, which anyone can list: treat its name as untrusted text.
        public bool Official;
        public DateTime LastHeartbeat;
    }

    // One HKQ ping over UDP straight to the game server, like Valve's A2S. Needs no session. Fails with
    // Timeout if no pong comes, ConnectionError if the port is closed or the platform has no UDP (WebGL).
    public class PingServerRequest
    {
        public string Address = "";
        public int QueryPort;
        // Defaults to one second.
        public TimeSpan? Timeout;
    }

    public class PingServerResult
    {
        public double RoundTripMs;
        // Straight from the server, so fresher than the list's (which can be 30 seconds old).
        public int Players;
        public int MaxPlayers;
        public bool HasPassword;
    }

    // Pings many servers at once, e.g. the whole server list.
    public class PingServersRequest
    {
        public List<ServerListing> Servers = new List<ServerListing>();
        // For each ping. Defaults to one second.
        public TimeSpan? Timeout;
        // How many pings are in flight at once.
        public int MaxConcurrent = 32;
    }

    public class PingServersResult
    {
        // By ListingId. A server that didn't answer is left out: show it without a ping, or hide it.
        public Dictionary<string, PingServerResult> Pings = new Dictionary<string, PingServerResult>();
    }

    // POST /api/browser/join. Needs a session. What a player gives a game server when joining, instead of
    // their session token: the server trades it for who the player is, and can't do anything else with it.
    // Get one just before connecting (it lasts two minutes and works once), and a new one for every attempt,
    // reconnects included. Set exactly one of ListingId, Address and GamePort together, or AnyOfficialServer.
    // Only ever ask for a server you chose from the list or from your own matchmaker, never for a listing id
    // or address a server sent you.
    public class GetJoinTicketRequest
    {
        // From GetServerList. Changes when the server restarts.
        public string? ListingId;
        // Or the listing's Address and GamePort, which survive a restart (favourites, recent servers, invites).
        public string? Address;
        public int GamePort;
        // Or a ticket any server with a server key may redeem: for an official server that isn't in the list
        // (direct connect, matchmaking). A community server can't redeem it.
        public bool AnyOfficialServer;
    }

    public class GetJoinTicketResult
    {
        // Starts with "hkj_". Send it to the game server as you connect.
        public string JoinTicket = "";
        public DateTime Expires;
    }
}
