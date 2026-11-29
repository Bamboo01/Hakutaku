#nullable enable

using System.Collections.Generic;

// The server SDK's request and result types, named after PlayFab's server API
// (PlayFab.ServerModels). They are mapped from the wire shapes in ServerContract.cs, so a change on
// the server is an edit there, not a breaking change for every game server.
namespace Hakutaku.ServerModels
{
    public class AuthenticateSessionTicketRequest
    {
        // The SessionTicket the player's client got from a login, sent to the game server when it joins.
        public string SessionTicket = "";
    }

    public class AuthenticateSessionTicketResult
    {
        public string PlayerId = "";
        public string? DisplayName;
    }

    // For GetUserReadOnlyData. PlayFab calls it GetUserDataRequest too.
    public class GetUserDataRequest
    {
        public string PlayerId = "";
        // The keys wanted. Null or empty means every key. A key the player doesn't have is left out of
        // the result, so treat a missing key as "not set yet".
        public List<string>? Keys;
    }

    public class GetUserDataResult
    {
        public string PlayerId = "";
        // Values are plain text, as in PlayFab. A number like XP comes back as "1200".
        public Dictionary<string, string> Data = new Dictionary<string, string>();
    }

    // For UpdateUserReadOnlyData. A write sets values and never adds to them, so retrying one is harmless.
    // At most 10 changes (sets plus removals) per call, and a key can't be both set and removed.
    public class UpdateUserDataRequest
    {
        public string PlayerId = "";
        public Dictionary<string, string>? Data;
        public List<string>? KeysToRemove;
    }

    public class UpdateUserDataResult
    {
        // How many keys were set, plus how many existing keys were removed.
        public int Updated;
    }

    // ---- Server browser

    // One heartbeat: everything the server says about itself, replacing what Hakutaku had. Send one every
    // HeartbeatSeconds (30) and whenever the info changes; HakutakuServerListing does both for you. The
    // listing's address is the IP Hakutaku sees the call come from, so make it from the game server itself.
    public class ServerHeartbeatRequest
    {
        // Where players connect (the game's own transport).
        public int GamePort;
        // Where HakutakuServerQueryResponder answers pings (UDP). Must be reachable from the internet:
        // Hakutaku pings it before the listing is shown, and players ping it for their latency.
        public int QueryPort;
        // 1-64 characters. Map 64, Mode 32 and Version 32 at most, all optional.
        public string Name = "";
        public string? Map;
        public string? Mode;
        public string? Version;
        public int Players;
        // 1-1024, and Players can't be more.
        public int MaxPlayers;
        public bool HasPassword;
        // Up to 10 tags of 1-24 letters, digits, _ . : or -
        public List<string>? Tags;
        // List without a server key, as a community server. Ignored when the API has a key (that listing
        // is official). With no key and this false the call fails with MissingServerKey, so an official
        // server whose HAKUTAKU_SERVER_KEY went missing never quietly turns into a community one.
        public bool Community;
        // A community listing's token, from its first heartbeat's result. Send it on every later heartbeat
        // and on RemoveServerListing. HakutakuServerListing keeps it for you.
        public string? ListingToken;
    }

    public class ServerHeartbeatResult
    {
        public string ListingId = "";
        // The address Hakutaku saw, which is what players will connect to.
        public string Address = "";
        public bool Official;
        // Only on the heartbeat that made a community listing. Keep it: nothing else can change or remove
        // the listing while it's live.
        public string? ListingToken;
        public int HeartbeatSeconds;
        // False when Hakutaku's regular recheck of the query port got no answer this time. The listing
        // stays up; it's hidden if the query port stays unreachable for 25 minutes.
        public bool QueryReachable;
    }

    // Takes the listing down at once, as the server shuts down, instead of after 90 seconds.
    public class RemoveServerListingRequest
    {
        public int GamePort;
        public bool Community;
        public string? ListingToken;
    }

    public class RemoveServerListingResult
    {
        public bool Removed;
    }

    // ---- Join tickets

    // What a joining player sends instead of their session token (the client gets it with GetJoinTicket).
    // HakutakuServerListing.RedeemJoinTicketAsync fills in everything but the ticket for you. A ticket works
    // once, so never retry a redeem: if the answer is lost, the player rejoins with a new ticket.
    public class RedeemJoinTicketRequest
    {
        public string JoinTicket = "";
        // This server's listing: tickets asked for it are the ones it may redeem. A keyed server that isn't
        // listed leaves it 0, and then only redeems tickets asked for with AnyOfficialServer.
        public int GamePort;
        // As in ServerHeartbeatRequest: redeem as a community server, with its ListingToken.
        public bool Community;
        public string? ListingToken;
    }

    public class RedeemJoinTicketResult
    {
        public string PlayerId = "";
        public string? DisplayName;
    }
}
