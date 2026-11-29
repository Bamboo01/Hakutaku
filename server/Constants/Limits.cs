/*!************************************************************************
\file   Limits.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   25th October 2026
\brief  This file defines the size limits on what a client can send:
        passwords, display names, identifiers, character names and event
        payloads.

        Checked by the handlers and quoted in ErrorMessages.cs.
**************************************************************************/
namespace server.Constants
{
    // size limits on what a client can send. messages that quote a limit are built from these
    // (see ErrorMessages) so a message can't drift from the check
    public static class Limits
    {
        // longest email address that can exist (rfc 5321). usernames, hardware ids and device tokens
        // share it so no identifying field can be huge
        public const int MaxIdentifierLength = 254;

        // admin and player passwords. the max stops an argon2 hash being fed a giant string
        public const int MinPasswordLength = 8;
        public const int MaxPasswordLength = 256;

        // playfab's limits for a display name
        public const int DisplayNameMinLength = 3;
        public const int DisplayNameMaxLength = 25;

        // character names and telemetry events. the data cap is bytes (not characters) since that's
        // what actually gets stored, and the whole list endpoint returns every row
        public const int CharacterNameMinLength = 1;
        public const int CharacterNameMaxLength = 50;
        public const int EventTypeMaxLength = 100;
        public const int EventDataMaxBytes = 10_000;

        // the ingestion service's batches. 500 events of at most 10 kb is 5 mb at the very worst, well
        // inside kestrel's 30 mb body limit. occurredAt is when the ingestion service received the event,
        // which can be a while before it's stored if the api was down, but never more than a day, and only
        // a little ahead of our clock (two machines' clocks are never exactly equal)
        public const int EventBatchMaxEvents = 500;
        public static readonly TimeSpan EventMaxAge = TimeSpan.FromHours(24);
        public static readonly TimeSpan EventMaxClockSkew = TimeSpan.FromMinutes(5);

        // what the owner calls a server key, e.g. "homelab"
        public const int ServerKeyNameMaxLength = 100;

        // player data, which a game server reads and writes. a value is text, and the cap is bytes (not
        // characters) since that's what gets stored. the per-request cap stops one call doing a lot of
        // writes, and the per-tier cap stops one player collecting keys forever
        public const int PlayerDataKeyMaxLength = 64;
        public const int PlayerDataValueMaxBytes = 16 * 1024;
        public const int PlayerDataMaxKeysPerTier = 100;
        public const int PlayerDataMaxChangesPerRequest = 10;

        // a session ticket is 43 characters (32 random bytes as base64url). anything much longer can't be
        // one, so it's refused before it is hashed
        public const int SessionTicketMaxLength = 512;

        // a server key is the same shape (32 random bytes as base64url, 43 characters), so it gets the same cap
        public const int ServerKeyMaxLength = 512;

        // the server browser. what a game server says about itself in a heartbeat, shown to every player who
        // opens the browser, so each field is short. players can't be more than maxPlayers
        public const int ListingNameMaxLength = 64;
        public const int ListingMapMaxLength = 64;
        public const int ListingModeMaxLength = 32;
        public const int ListingVersionMaxLength = 32;
        public const int ListingMaxPlayers = 1024;
        public const int ListingMaxTags = 10;
        public const int ListingTagMaxLength = 24;

        // a listing token is the same shape as a session ticket (32 random bytes as base64url)
        public const int ListingTokenMaxLength = 512;

        // live keyless listings one ip can have at once. a homelab or a lan party runs a few servers, not dozens
        public const int KeylessListingsPerAddress = 10;

        // the most rows the list route answers with. the client sorts and filters them itself
        public const int ListingPageSize = 500;

        // a join ticket: what a player hands a game server instead of their session token. it only lets that
        // one server (or, with no listing, any official server) learn who the player is, once, for two minutes.
        // two minutes and not less, since a client may load a level between asking for one and connecting
        public static readonly TimeSpan JoinTicketTtl = TimeSpan.FromMinutes(2);
        // so a server, the sdk, a log or a secret scanner can tell one from a session token at a glance
        public const string JoinTicketPrefix = "hkj_";
        // the prefix and 32 random bytes as base64url are 47 characters
        public const int JoinTicketMaxLength = 128;
    }
}
