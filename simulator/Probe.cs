/*!************************************************************************
\file   Probe.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   25th October 2026
\brief  This file defines the probe command of the simulator. It registers
        mock players, takes the first through the account flows, then has
        each player try every route beyond player auth, and compares what
        happened with what was expected. The run exits with 1 on any
        surprise.

        Started from Program.cs. Uses MockPlayer and Report, and
        ServerKeyChecks (which runs PlayerDataChecks) when it is given the
        owner's password, and GivenKeyChecks when it is given server keys.
        AccessChecks lists every non-player route and what a player token
        should get, so update it when a route opens to players.
**************************************************************************/
using Hakutaku;
using Hakutaku.ClientModels;

namespace simulator
{
    enum Expect
    {
        Ok,
        BadRequest,
        Unauthorized,
        Forbidden,
        Conflict,
        TooManyRequests,
        // 401 or 403, which is what the admin gate answers locally or through the tunnel.
        // Against any other host 404 counts too, since that's Caddy's answer on the public
        // domain for a route that isn't public (see Report).
        Denied,
    }

    // The scripted run: makes mock players, takes one through the account flows, then has
    // every one of them try the routes beyond player auth. Each step is checked against
    // what the server is supposed to do, so the run doubles as a regression check.
    static class Probe
    {
        // Every route a player token shouldn't open yet, and what it should get. When the
        // server opens one to players (TODO.md item 2), change its Expect here so the probe
        // holds the server to the new rule.
        public static readonly (string Label, Expect Expect, Func<HakutakuClientInstanceAPI, Task<HakutakuError?>> Call)[] AccessChecks =
        [
            ("WritePlayerEvent       POST /api/events", Expect.Denied, async c => (await c.WritePlayerEventAsync(new WriteClientPlayerEventRequest
            {
                EventName = "sim_probe",
                Body = new Dictionary<string, object> { ["source"] = "simulator" },
            })).Error),
            ("GetAllUsersCharacters  GET /api/characters", Expect.Denied, async c => (await c.GetAllUsersCharactersAsync(new ListUsersCharactersRequest())).Error),
            ("GrantCharacterToUser   POST /api/characters", Expect.Denied, async c => (await c.GrantCharacterToUserAsync(new GrantCharacterToUserRequest { CharacterName = "sim" })).Error),
            // No SDK method for these: no game client should ever call them.
            ("raw                    GET /api/players", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/players")).Error),
            ("raw                    POST /api/players", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", "/api/players", """{}""")).Error),
            // The admin's view of one player and their data: a player can't even read their own this way.
            ("raw                    GET /api/players/{id}", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", $"/api/players/{c.authenticationContext.PlayerId}")).Error),
            ("raw                    GET /api/players/{id}/data", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", $"/api/players/{c.authenticationContext.PlayerId}/data")).Error),
            ("raw                    POST /api/players/{id}/data", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", $"/api/players/{c.authenticationContext.PlayerId}/data?tier=ReadOnly", """{"data":{"Xp":"999999"}}""")).Error),
            ("raw                    GET /api/events", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/events")).Error),
            ("raw                    GET /api/admin/me", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/admin/me")).Error),
            ("raw                    GET /api/admin/admins", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/admin/admins")).Error),
            ("raw                    GET /api/admin/server-keys", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/admin/server-keys")).Error),
            ("raw                    POST /api/admin/server-keys", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", "/api/admin/server-keys", """{"name":"sim"}""")).Error),
            ("raw                    GET /api/admin/server-listings", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/admin/server-listings")).Error),
            // A player token isn't a server key, so the server routes refuse it too.
            ("raw                    GET /api/server/ping", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", "/api/server/ping")).Error),
            // Nor can a player validate tickets: the ticket check is the game server's, behind its key.
            ("raw                    POST /api/server/sessions/validate", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", "/api/server/sessions/validate", $$"""{"ticket":"{{c.authenticationContext.SessionTicket}}"}""")).Error),
            // Even a player's own id and token don't open their own data: that takes a server key.
            ("raw                    GET /api/server/players/{id}/data", Expect.Denied, async c => (await c.SendRawRequestAsync("GET", $"/api/server/players/{c.authenticationContext.PlayerId}/data?tier=ReadOnly")).Error),
            ("raw                    POST /api/server/players/{id}/data", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", $"/api/server/players/{c.authenticationContext.PlayerId}/data?tier=ReadOnly", """{"data":{"Xp":"999999"}}""")).Error),
            // The server list is open to players (that's what it's for); listing a server as official takes a key.
            ("GetServerList          GET /api/browser/servers", Expect.Ok, async c => (await c.GetServerListAsync(new GetServerListRequest())).Error),
            ("raw                    POST /api/server/browser/heartbeat", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", "/api/server/browser/heartbeat", """{"gamePort":7777,"queryPort":7778,"name":"sim","players":0,"maxPlayers":1}""")).Error),
            // a player may get a join ticket, but only a server key redeems one on this route
            ("GetJoinTicket          POST /api/browser/join", Expect.Ok, async c => (await c.GetJoinTicketAsync(new GetJoinTicketRequest { AnyOfficialServer = true })).Error),
            ("raw                    POST /api/server/browser/join/redeem", Expect.Denied, async c => (await c.SendRawRequestAsync("POST", "/api/server/browser/join/redeem", """{"joinTicket":"hkj_sim"}""")).Error),
        ];

        public static async Task<int> RunAsync(string url, int playerCount, string? adminPassword = null, GivenKeys? givenKeys = null)
        {
            var report = new Report(url);

            Report.Heading($"Registering {playerCount} mock player(s)");
            var players = new List<MockPlayer>();
            for (var i = 1; i <= playerCount; i++)
            {
                var player = new MockPlayer($"player-{i}", url);
                var wanted = $"Sim {player.Name}";
                var login = await RetryIfLimited(() => player.Client.RegisterGuestAsync(new RegisterGuestRequest { HardwareId = player.HardwareId, DisplayName = wanted }));
                if (login.Error?.Error == HakutakuErrorCode.ConnectionError)
                {
                    Report.Problem($"Can't reach {url}: {login.Error.ErrorMessage}. Is the server running?");
                    return 1;
                }
                report.Check(player.Name, "RegisterGuest (named)", Expect.Ok, login.Error, login.Result?.PlayerId);
                if (login.Result == null) continue;

                report.Assert(player.Name, "  ...has the display name it asked for", login.Result.DisplayName == wanted, login.Result.DisplayName);
                report.Assert(player.Name, "  ...and a device token to keep", !string.IsNullOrEmpty(login.Result.DeviceToken),
                    $"{login.Result.DeviceToken?.Length ?? 0} characters");
                player.DisplayName = login.Result.DisplayName;
                player.DeviceToken = login.Result.DeviceToken;
                players.Add(player);
            }

            if (players.Count > 0)
            {
                Report.Heading($"Account flows, as {players[0].Name}");
                await AccountFlows(url, players[0], players.Count > 1 ? players[1] : null, report);

                Report.Heading("Routes beyond player auth, as each player");
                foreach (var player in players)
                    await RunAccessChecks(player, report);
            }

            await BrowserChecks.RunAsync(url, players.FirstOrDefault(), report);

            // Needs the owner's session, which no player has, so it only runs when given the password.
            if (adminPassword is null)
                Report.Note("Server key checks skipped. Give the owner's password (--admin-password, or HAKUTAKU_ADMIN_PASSWORD) to run them.");
            else
                await ServerKeyChecks.RunAsync(url, adminPassword, players.FirstOrDefault()?.PlayerId, report);

            // for production, where the probe can't make keys: keys made on the keys page and handed in
            if (givenKeys is { Any: true })
                await GivenKeyChecks.RunAsync(url, givenKeys, report);

            report.PrintSummary();
            return report.Failed == 0 ? 0 : 1;
        }

        static async Task AccountFlows(string url, MockPlayer player, MockPlayer? other, Report report)
        {
            var c = player.Client;
            var playerId = player.PlayerId;
            // Someone who isn't logged in as anybody.
            var stranger = new HakutakuClientInstanceAPI(new HakutakuApiSettings { ServerUrl = url });

            // The device token signs the same player back in, with a new session.
            var again = await RetryIfLimited(() => c.LoginWithDeviceTokenAsync(new LoginWithDeviceTokenRequest { DeviceToken = player.DeviceToken }));
            report.Check(player.Name, "LoginWithDeviceToken", Expect.Ok, again.Error);
            if (again.Result != null)
            {
                report.Assert(player.Name, "  ...is the same player", again.Result.PlayerId == playerId, again.Result.PlayerId);
                report.Assert(player.Name, "  ...with its display name", again.Result.DisplayName == player.DisplayName, again.Result.DisplayName);
            }

            var unknownToken = await RetryIfLimited(() => stranger.LoginWithDeviceTokenAsync(new LoginWithDeviceTokenRequest { DeviceToken = "made-up-device-token" }));
            report.Check("stranger", "LoginWithDeviceToken (made-up token)", Expect.Unauthorized, unknownToken.Error);

            // The hardware ID is only recorded, so registering the same hardware again makes a
            // new player rather than handing out this one.
            var sameHardware = new HakutakuClientInstanceAPI(new HakutakuApiSettings { ServerUrl = url });
            var twin = await RetryIfLimited(() => sameHardware.RegisterGuestAsync(new RegisterGuestRequest { HardwareId = player.HardwareId }));
            report.Check(player.Name, "RegisterGuest (same hardware ID again)", Expect.Ok, twin.Error);
            if (twin.Result != null)
                report.Assert(player.Name, "  ...is a different player", twin.Result.PlayerId != playerId, twin.Result.PlayerId);

            // What a client from before device tokens sends: a deviceId and no hardwareId.
            var oldClient = await RetryIfLimited(() => stranger.SendRawRequestAsync("POST", "/api/players/register", """{"deviceId":"old-client-device-id"}"""));
            report.Check("stranger", "raw POST /api/players/register (old deviceId body)", Expect.BadRequest, oldClient.Error);

            // Stored trimmed. display-name is limited per player (see below), not per IP, so these
            // cost nothing against the per-IP limits.
            const string newName = "Sir Simulator";
            var rename = await c.UpdateUserTitleDisplayNameAsync(new UpdateUserTitleDisplayNameRequest { DisplayName = $"  {newName}  " });
            report.Check(player.Name, "UpdateUserTitleDisplayName", Expect.Ok, rename.Error, rename.Result?.DisplayName);
            if (rename.Result != null)
            {
                report.Assert(player.Name, "  ...is stored trimmed", rename.Result.DisplayName == newName, rename.Result.DisplayName);
                player.DisplayName = rename.Result.DisplayName;
            }

            // Display names aren't unique, so someone else can have the same one.
            if (other != null)
            {
                var same = await other.Client.UpdateUserTitleDisplayNameAsync(new UpdateUserTitleDisplayNameRequest { DisplayName = newName });
                report.Check(other.Name, $"UpdateUserTitleDisplayName ({player.Name}'s name)", Expect.Ok, same.Error);
            }

            foreach (var (label, bad) in new[] { ("too short", "ab"), ("too long", new string('x', 26)), ("control character", "bad\nname") })
            {
                var refused = await c.UpdateUserTitleDisplayNameAsync(new UpdateUserTitleDisplayNameRequest { DisplayName = bad });
                report.Check(player.Name, $"UpdateUserTitleDisplayName ({label})", Expect.BadRequest, refused.Error);
            }

            // Limited per player: 5 tries an hour, and every try with a valid token counts, refused names
            // included. The rename and the three refused names used four, so the 5th goes through and the
            // 6th is turned away.
            var fifth = await c.UpdateUserTitleDisplayNameAsync(new UpdateUserTitleDisplayNameRequest { DisplayName = newName });
            report.Check(player.Name, "UpdateUserTitleDisplayName (5th this hour)", Expect.Ok, fifth.Error);
            var sixth = await c.UpdateUserTitleDisplayNameAsync(new UpdateUserTitleDisplayNameRequest { DisplayName = newName });
            report.Check(player.Name, "UpdateUserTitleDisplayName (6th this hour)", Expect.TooManyRequests, sixth.Error);

            player.Email = MockPlayer.NewEmail();
            player.Password = MockPlayer.NewPassword();
            var link = await c.LinkEmailAddressAsync(new LinkEmailAddressRequest { Email = player.Email, Password = player.Password });
            report.Check(player.Name, "LinkEmailAddress", Expect.Ok, link.Error, link.Result?.Email);

            var second = await c.LinkEmailAddressAsync(new LinkEmailAddressRequest { Email = MockPlayer.NewEmail(), Password = player.Password });
            report.Check(player.Name, "LinkEmailAddress (a second email)", Expect.Conflict, second.Error);

            if (other != null)
            {
                // the email already belongs to player-1, but the answer must look exactly like a real link, so
                // nobody can use this call to find out which emails have accounts
                var taken = await other.Client.LinkEmailAddressAsync(new LinkEmailAddressRequest { Email = player.Email, Password = MockPlayer.NewPassword() });
                report.Check(other.Name, $"LinkEmailAddress ({player.Name}'s email, looks like a normal link)", Expect.Ok, taken.Error);
            }

            // The device token is removed when the email is verified, not when it is linked,
            // so a mistyped address can't strand a guest. Verifying for real needs the mailed
            // code, so that half is checked by hand in the shell.
            var stillWorks = await RetryIfLimited(() => c.LoginWithDeviceTokenAsync(new LoginWithDeviceTokenRequest { DeviceToken = player.DeviceToken }));
            report.Check(player.Name, "LoginWithDeviceToken (email linked, unverified)", Expect.Ok, stillWorks.Error);

            // The real code is only mailed (or, with no SMTP, logged by the server), so the
            // probe can only check that a wrong one is refused. Use the shell for the real one.
            var verify = await RetryIfLimited(() => c.VerifyEmailAsync(new VerifyEmailRequest { Code = "000000" }));
            report.Check(player.Name, "VerifyEmail (wrong code)", Expect.BadRequest, verify.Error);

            // An email isn't a way in until it's verified, even with the right password.
            // Logging in for real needs the mailed code, so the shell covers that half.
            var login = await RetryIfLimited(() => c.LoginWithEmailAddressAsync(new LoginWithEmailAddressRequest { Email = player.Email, Password = player.Password }));
            report.Check(player.Name, "LoginWithEmailAddress (unverified email)", Expect.Forbidden, login.Error);

            var wrongPassword = await RetryIfLimited(() => stranger.LoginWithEmailAddressAsync(new LoginWithEmailAddressRequest { Email = player.Email, Password = "not-the-password" }));
            report.Check("stranger", "LoginWithEmailAddress (unverified, wrong password)", Expect.Unauthorized, wrongPassword.Error);

            var unknown = await RetryIfLimited(() => stranger.LoginWithEmailAddressAsync(new LoginWithEmailAddressRequest { Email = MockPlayer.NewEmail(), Password = "not-the-password" }));
            report.Check("stranger", "LoginWithEmailAddress (unknown email)", Expect.Unauthorized, unknown.Error);

            // Same answer for any address, so it can't be used to find accounts. This one is
            // unverified, so no code is actually made.
            var forgot = await RetryIfLimited(() => stranger.SendAccountRecoveryEmailAsync(new SendAccountRecoveryEmailRequest { Email = player.Email }));
            report.Check("stranger", "SendAccountRecoveryEmail", Expect.Ok, forgot.Error);

            var reset = await RetryIfLimited(() => stranger.ResetPasswordAsync(new ResetPasswordRequest { Email = player.Email, Code = "000000", NewPassword = MockPlayer.NewPassword() }));
            report.Check("stranger", "ResetPassword (made-up code)", Expect.BadRequest, reset.Error);

            // The SDK won't send a session call without a session, so these go around it.
            var noToken = await stranger.SendRawRequestAsync("POST", "/api/players/link/email", """{"email":"sim@example.com","password":"sim-password"}""");
            report.Check("stranger", "raw POST /api/players/link/email (no token)", Expect.Unauthorized, noToken.Error);

            var noTokenName = await stranger.SendRawRequestAsync("POST", "/api/players/display-name", """{"displayName":"Sneaky"}""");
            report.Check("stranger", "raw POST /api/players/display-name (no token)", Expect.Unauthorized, noTokenName.Error);

            var forged = new HakutakuClientInstanceAPI(new HakutakuApiSettings { ServerUrl = url });
            forged.authenticationContext.SessionTicket = "made-up-token";
            var forgedLink = await forged.LinkEmailAddressAsync(new LinkEmailAddressRequest { Email = MockPlayer.NewEmail(), Password = MockPlayer.NewPassword() });
            report.Check("stranger", "LinkEmailAddress (made-up token)", Expect.Unauthorized, forgedLink.Error);
        }

        public static async Task RunAccessChecks(MockPlayer player, Report report)
        {
            foreach (var (label, expect, call) in AccessChecks)
                report.Check(player.Name, label, expect, await call(player.Client));
        }

        // register, both logins and the four mail routes each allow 5 calls a minute per IP, and
        // the server sends no Retry-After, so a 429 waits and tries again instead of failing
        // the run. A rejected call doesn't use up the limit, so polling every 10 s is fine.
        static async Task<HakutakuResult<T>> RetryIfLimited<T>(Func<Task<HakutakuResult<T>>> call) where T : class
        {
            const int RetrySeconds = 10, GiveUpSeconds = 70;
            for (var waited = 0; ; waited += RetrySeconds)
            {
                var result = await call();
                if (result.Error?.Error != HakutakuErrorCode.TooManyRequests || waited >= GiveUpSeconds)
                    return result;
                Report.Note($"rate-limited on {result.Error.ApiEndpoint}, retrying in {RetrySeconds} s");
                await Task.Delay(TimeSpan.FromSeconds(RetrySeconds));
            }
        }
    }
}
