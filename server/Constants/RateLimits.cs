/*!************************************************************************
\file   RateLimits.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   25th October 2026
\brief  This file defines the names of the rate limit policies (admin login,
        player register, device login, email login, mail and link email).
        Each name is used twice: where the policy is created and on the
        routes it limits.

        Policies are created in Hosting/RateLimiting.cs and applied in
        AdminRoutes.cs and PlayerAuthRoutes.cs.
**************************************************************************/
namespace server.Constants
{
    public static class RateLimits
    {
        // policy names. each is used twice: where the policy is made (RateLimiting.cs) and on the routes it
        // limits. a group of routes gets its own policy so one group can't use up another's allowance
        public const string AdminLogin = "admin-login";

        // public and unauthenticated, so this is all that stands between registration and someone
        // spamming it to fill the table
        public const string PlayerRegister = "player-register";

        // email login is public too, and every attempt costs an argon2 hash
        public const string PlayerLogin = "player-login";

        // device login. a device token can't be guessed, so this only caps load
        public const string PlayerDeviceLogin = "player-device-login";

        // the mail routes (verify, resend, forgot, reset). each one sends an email or lets someone
        // guess a code, so they share one limit
        public const string PlayerMail = "player-mail";

        // link email hashes a password and can send mail, and a session is free to get, so it is limited too
        public const string PlayerLink = "player-link";

        // the server browser's heartbeats and removes, keyed and keyless alike. 60 a minute is about 25 servers
        // behind one ip at the 30 second interval, with room for the info updates in between. it also caps how
        // many udp probes one ip can make hakutaku send (always to that same ip)
        public const string ServerBrowser = "server-browser";
        public const int ServerBrowserPermitLimit = 60;

        // the server list, which every player calls when they open the browser. a room of players behind one ip
        // all refresh it, so it's loose like device login
        public const string ServerList = "server-list";
        public const int ServerListPermitLimit = 60;

        // join tickets. asking for one is per ip loosely (a playtest behind one nat all join at the map change)
        // and then per player once the token is checked (JoinTicketLimiter), which is the real cap on the table.
        // a community server redeeming them is per ip too; a keyed one isn't limited, like sessions/validate,
        // since the key is the gate and a shared bucket would let junk sent to the public route starve it
        public const string JoinTicketIssue = "join-ticket-issue";
        public const int JoinTicketIssuePermitLimit = 300;
        public const int JoinTicketsPerPlayer = 30;
        public const string JoinTicketRedeem = "join-ticket-redeem";
        public const int JoinTicketRedeemPermitLimit = 300;

        // display name changes are limited per player instead of per ip: DisplayNameLimiter counts them
        // once the token is checked, so players on one shared ip don't use up each other's changes
        public const int DisplayNameChanges = 5;
        public static readonly TimeSpan DisplayNameWindow = TimeSpan.FromHours(1);

        // codes mailed to one account (per purpose) in 24 hours, on top of the one-a-minute gap. without
        // it, forgot password could be used to flood someone's inbox, one mail a minute, all day
        public const int CodesPerDay = 5;

        // most policies allow this many requests per client ip in each window
        public const int PermitLimit = 5;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        // register and device login are what every copy of the game calls on launch, so a room of players
        // behind one ip (a lab, a playtest, a shared nat) all land on them in the same minute. device tokens
        // can't be guessed and a guest costs no hashing, so these are about load and table spam only, and can
        // be much looser than the routes that check a password or send mail
        public const int RegisterPermitLimit = 30;
        public const int DeviceLoginPermitLimit = 60;

        // what a request with no known ip is counted under, so they all share one allowance
        public const string UnknownClient = "unknown";
    }
}
