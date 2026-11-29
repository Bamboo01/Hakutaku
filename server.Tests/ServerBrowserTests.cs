/*!************************************************************************
\file   ServerBrowserTests.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the integration tests for the server browser:
        keyless (community) and keyed (official) heartbeats, the address
        always being the one the request came from, the query port check,
        who may change or remove a listing, the per-address cap, what the
        list shows and hides (stale rows, revoked keys, an old query check),
        and the rate limit.

        Runs against the real server through HakutakuFactory, with its fake
        UDP probe. Tests Endpoints/Browser and ServerBrowserService.
**************************************************************************/
using System.Net;
using System.Text.Json;
using server.Constants;
using server.Services;
using server.Tests.Support;

namespace server.Tests
{
    [Trait("Category", "Integration")]
    public class ServerBrowserTests(HakutakuFactory app) : IClassFixture<HakutakuFactory>
    {
        const string KeylessHeartbeat = "/api/browser/heartbeat";
        const string KeyedHeartbeat = "/api/server/browser/heartbeat";
        const string KeylessRemove = "/api/browser/remove";
        const string KeyedRemove = "/api/server/browser/remove";
        const string List = "/api/browser/servers";

        readonly ApiClient api = app.Api();

        // a public address per test (from the documentation ranges, which the browser treats as public), so
        // tests never share a listing, the per-address cap or the rate limit
        static int next;
        static string PublicIp()
        {
            var n = Interlocked.Increment(ref next);
            return $"203.0.{113 + (n >> 8) % 2}.{n & 255}";
        }

        static object Info(int gamePort = 7777, int queryPort = 7778, string name = "Test server", int players = 3, int maxPlayers = 16,
            string? version = "1.0", string? token = null, string[]? tags = null) =>
            new { gamePort, queryPort, name, map = "Docks", mode = "coop", version, players, maxPlayers, hasPassword = false, tags = tags ?? ["eu"], listingToken = token };

        async Task<string> MakeKey()
        {
            var owner = app.Api();
            await owner.LoginAdmin("admin", HakutakuFactory.OwnerPassword);
            var reply = await owner.Post("/api/admin/server-keys", new { name = "browser-" + Guid.NewGuid().ToString("N")[..8] });
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return reply.Json.GetProperty("key").GetString()!;
        }

        async Task<List<JsonElement>> Listed(string? query = null)
        {
            var guest = await api.RegisterGuest();
            var reply = await api.Get(List + query, token: guest.Token);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return reply.Json.GetProperty("servers").EnumerateArray().ToList();
        }

        async Task<JsonElement?> ListedAt(string ip, int gamePort = 7777) =>
            (await Listed()).Cast<JsonElement?>().FirstOrDefault(s => s!.Value.GetProperty("address").GetString() == ip && s.Value.GetProperty("gamePort").GetInt32() == gamePort);

        static string Code(Reply reply) => reply.Json.GetProperty("code").GetString()!;

        // ---- community (keyless) listings

        [Fact]
        public async Task A_keyless_heartbeat_lists_a_community_server_at_the_address_it_came_from()
        {
            var ip = PublicIp();
            var reply = await api.Post(KeylessHeartbeat, Info(), ip: ip);

            Assert.Equal(HttpStatusCode.OK, reply.Status);
            var json = reply.Json;
            Assert.Equal(ip, json.GetProperty("address").GetString());
            Assert.False(json.GetProperty("official").GetBoolean());
            Assert.False(string.IsNullOrEmpty(json.GetProperty("listingToken").GetString()));
            Assert.Equal(30, json.GetProperty("heartbeatSeconds").GetInt32());
            Assert.Equal(1, app.Probe.ProbesSentTo(ip, 7778));

            var listed = (await ListedAt(ip))!.Value;
            Assert.Equal("Test server", listed.GetProperty("name").GetString());
            Assert.Equal(7778, listed.GetProperty("queryPort").GetInt32());
            Assert.Equal(3, listed.GetProperty("players").GetInt32());
            Assert.False(listed.GetProperty("official").GetBoolean());
            Assert.Equal("eu", listed.GetProperty("tags")[0].GetString());
        }

        [Fact]
        public async Task Later_heartbeats_need_the_token_and_update_the_info_without_probing_again()
        {
            var ip = PublicIp();
            var token = (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Json.GetProperty("listingToken").GetString();

            var without = await api.Post(KeylessHeartbeat, Info(players: 9), ip: ip);
            Assert.Equal(HttpStatusCode.Conflict, without.Status);
            Assert.Equal("listing_owned", Code(without));

            var with = await api.Post(KeylessHeartbeat, Info(players: 9, token: token), ip: ip);
            Assert.Equal(HttpStatusCode.OK, with.Status);
            Assert.Equal(JsonValueKind.Null, with.Json.GetProperty("listingToken").ValueKind);
            Assert.Equal(9, (await ListedAt(ip))!.Value.GetProperty("players").GetInt32());
            // the query port was checked once, on the first heartbeat, and isn't due again for 10 minutes
            Assert.Equal(1, app.Probe.ProbesSentTo(ip, 7778));
        }

        [Fact]
        public async Task An_unreachable_query_port_is_refused_with_the_address_hakutaku_saw()
        {
            var ip = PublicIp();
            app.Probe.Kill(ip, 7778);

            var reply = await api.Post(KeylessHeartbeat, Info(), ip: ip);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, reply.Status);
            Assert.Equal("query_unreachable", Code(reply));
            Assert.Equal(ip, reply.Json.GetProperty("address").GetString());
            Assert.Null(await ListedAt(ip));
        }

        [Fact]
        public async Task Moving_to_another_query_port_has_to_pass_the_check_and_a_failed_move_changes_nothing()
        {
            var ip = PublicIp();
            var token = (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Json.GetProperty("listingToken").GetString();
            app.Probe.Kill(ip, 9999);

            var moved = await api.Post(KeylessHeartbeat, Info(queryPort: 9999, token: token), ip: ip);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, moved.Status);
            Assert.Equal(7778, (await ListedAt(ip))!.Value.GetProperty("queryPort").GetInt32());
        }

        [Fact]
        public async Task A_failed_recheck_keeps_the_listing_and_only_an_old_check_hides_it()
        {
            var ip = PublicIp();
            var token = (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Json.GetProperty("listingToken").GetString();
            // the check is due again, and this time nothing answers (a lost packet, or someone flooding the port)
            await app.Run($"update server_listings set last_verified_at = now() - interval '11 minutes' where address = '{ip}'");
            app.Probe.Kill(ip, 7778);

            var reply = await api.Post(KeylessHeartbeat, Info(token: token), ip: ip);

            Assert.Equal(HttpStatusCode.OK, reply.Status);
            Assert.False(reply.Json.GetProperty("queryReachable").GetBoolean());
            Assert.NotNull(await ListedAt(ip));

            await app.Run($"update server_listings set last_verified_at = now() - interval '26 minutes' where address = '{ip}'");
            Assert.Null(await ListedAt(ip));
        }

        [Fact]
        public async Task A_loopback_or_private_address_is_refused()
        {
            foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "192.168.0.5", "172.20.0.1", "169.254.1.1", "100.64.0.1" })
            {
                var reply = await api.Post(KeylessHeartbeat, Info(), ip: ip);
                Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
                Assert.Equal("address_not_public", Code(reply));
            }
        }

        [Fact]
        public async Task A_bad_body_is_a_400_and_probes_nothing()
        {
            var ip = PublicIp();
            object[] bad =
            [
                new { gamePort = 0, queryPort = 7778, name = "x", players = 0, maxPlayers = 4 },
                new { gamePort = 7777, queryPort = 70000, name = "x", players = 0, maxPlayers = 4 },
                new { gamePort = 7777, queryPort = 7778, name = "", players = 0, maxPlayers = 4 },
                new { gamePort = 7777, queryPort = 7778, name = new string('x', Limits.ListingNameMaxLength + 1), players = 0, maxPlayers = 4 },
                new { gamePort = 7777, queryPort = 7778, name = "bad\nname", players = 0, maxPlayers = 4 },
                new { gamePort = 7777, queryPort = 7778, name = "x", players = 5, maxPlayers = 4 },
                new { gamePort = 7777, queryPort = 7778, name = "x", players = 0, maxPlayers = 0 },
                new { gamePort = 7777, queryPort = 7778, name = "x", players = 0, maxPlayers = 4, tags = new[] { "no spaces" } },
            ];
            foreach (var body in bad)
                Assert.Equal(HttpStatusCode.BadRequest, (await api.Post(KeylessHeartbeat, body, ip: ip)).Status);
            Assert.Equal(0, app.Probe.ProbesSentTo(ip, 7778));
        }

        [Fact]
        public async Task One_address_can_have_ten_community_listings_and_no_more()
        {
            var ip = PublicIp();
            for (var i = 0; i < Limits.KeylessListingsPerAddress; i++)
                Assert.Equal(HttpStatusCode.OK, (await api.Post(KeylessHeartbeat, Info(gamePort: 7000 + i), ip: ip)).Status);

            var over = await api.Post(KeylessHeartbeat, Info(gamePort: 7100), ip: ip);
            Assert.Equal(HttpStatusCode.TooManyRequests, over.Status);
            Assert.Equal("too_many_listings", Code(over));

            // one that stopped heartbeating stops counting once it's stale
            await app.Run($"update server_listings set last_heartbeat_at = now() - interval '2 minutes' where address = '{ip}' and game_port = 7000");
            Assert.Equal(HttpStatusCode.OK, (await api.Post(KeylessHeartbeat, Info(gamePort: 7100), ip: ip)).Status);
        }

        [Fact]
        public async Task A_stale_listing_is_hidden_and_anyone_at_that_address_can_take_it()
        {
            var ip = PublicIp();
            await api.Post(KeylessHeartbeat, Info(), ip: ip);
            await app.Run($"update server_listings set last_heartbeat_at = now() - interval '91 seconds' where address = '{ip}'");

            Assert.Null(await ListedAt(ip));

            // the old owner's token is gone with its server, so a restarted server gets the listing back
            var restarted = await api.Post(KeylessHeartbeat, Info(name: "Restarted"), ip: ip);
            Assert.Equal(HttpStatusCode.OK, restarted.Status);
            Assert.False(string.IsNullOrEmpty(restarted.Json.GetProperty("listingToken").GetString()));
            Assert.Equal("Restarted", (await ListedAt(ip))!.Value.GetProperty("name").GetString());
        }

        [Fact]
        public async Task Rows_quiet_for_ten_minutes_are_deleted_by_the_next_heartbeat()
        {
            var ip = PublicIp();
            await api.Post(KeylessHeartbeat, Info(), ip: ip);
            await app.Run($"update server_listings set last_heartbeat_at = now() - interval '11 minutes' where address = '{ip}'");

            await api.Post(KeylessHeartbeat, Info(), ip: PublicIp());

            Assert.Equal(0L, await app.Scalar<long>($"select count(*) from server_listings where address = '{ip}'"));
        }

        // ---- removing

        [Fact]
        public async Task A_community_listing_is_removed_only_with_its_token()
        {
            var ip = PublicIp();
            var token = (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Json.GetProperty("listingToken").GetString();

            Assert.Equal(HttpStatusCode.Conflict, (await api.Post(KeylessRemove, new { gamePort = 7777 }, ip: ip)).Status);
            Assert.Equal(HttpStatusCode.Conflict, (await api.Post(KeylessRemove, new { gamePort = 7777, listingToken = "not-it" }, ip: ip)).Status);
            // the right token, but from somewhere else: it's another address's listing at that port, of which there is none
            Assert.Equal(HttpStatusCode.NotFound, (await api.Post(KeylessRemove, new { gamePort = 7777, listingToken = token }, ip: PublicIp())).Status);

            var removed = await api.Post(KeylessRemove, new { gamePort = 7777, listingToken = token }, ip: ip);
            Assert.Equal(HttpStatusCode.OK, removed.Status);
            Assert.Null(await ListedAt(ip));
            Assert.Equal(HttpStatusCode.NotFound, (await api.Post(KeylessRemove, new { gamePort = 7777, listingToken = token }, ip: ip)).Status);
        }

        // ---- official (keyed) listings

        [Fact]
        public async Task A_keyed_heartbeat_is_official_and_listed_first()
        {
            var key = await MakeKey();
            var ip = PublicIp();
            await api.Post(KeylessHeartbeat, Info(gamePort: 6000, players: 15), ip: PublicIp());

            var reply = await api.Post(KeyedHeartbeat, Info(gamePort: 6001, players: 0), ip: ip, serverKey: key);

            Assert.Equal(HttpStatusCode.OK, reply.Status);
            Assert.True(reply.Json.GetProperty("official").GetBoolean());
            Assert.Equal(JsonValueKind.Null, reply.Json.GetProperty("listingToken").ValueKind);
            var all = await Listed();
            Assert.True(all[0].GetProperty("official").GetBoolean(), "official servers come first, however empty");
            Assert.Contains(all, s => s.GetProperty("address").GetString() == ip && s.GetProperty("official").GetBoolean());
            Assert.All(await Listed("?official=true"), s => Assert.True(s.GetProperty("official").GetBoolean()));
        }

        [Fact]
        public async Task The_keyed_route_still_needs_a_key()
        {
            var reply = await api.Post(KeyedHeartbeat, Info(), ip: PublicIp());
            Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
        }

        [Fact]
        public async Task A_key_takes_over_a_community_listing_but_never_the_other_way_round()
        {
            var key = await MakeKey();
            var ip = PublicIp();
            var token = (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Json.GetProperty("listingToken").GetString();

            var taken = await api.Post(KeyedHeartbeat, Info(name: "Official now"), ip: ip, serverKey: key);
            Assert.Equal(HttpStatusCode.OK, taken.Status);
            Assert.True((await ListedAt(ip))!.Value.GetProperty("official").GetBoolean());

            var back = await api.Post(KeylessHeartbeat, Info(token: token), ip: ip);
            Assert.Equal(HttpStatusCode.Conflict, back.Status);
            Assert.Equal(HttpStatusCode.Conflict, (await api.Post(KeylessRemove, new { gamePort = 7777, listingToken = token }, ip: ip)).Status);
        }

        [Fact]
        public async Task A_second_key_cant_take_a_live_listing_from_the_first()
        {
            var first = await MakeKey();
            var second = await MakeKey();
            var ip = PublicIp();
            await api.Post(KeyedHeartbeat, Info(), ip: ip, serverKey: first);

            Assert.Equal(HttpStatusCode.Conflict, (await api.Post(KeyedHeartbeat, Info(), ip: ip, serverKey: second)).Status);
            Assert.Equal(HttpStatusCode.Conflict, (await api.Post(KeyedRemove, new { gamePort = 7777 }, ip: ip, serverKey: second)).Status);
            Assert.Equal(HttpStatusCode.OK, (await api.Post(KeyedRemove, new { gamePort = 7777 }, ip: ip, serverKey: first)).Status);
        }

        [Fact]
        public async Task Revoking_a_key_hides_its_listings_at_once()
        {
            var owner = app.Api();
            await owner.LoginAdmin("admin", HakutakuFactory.OwnerPassword);
            var made = (await owner.Post("/api/admin/server-keys", new { name = "browser-revoke" })).Json;
            var ip = PublicIp();
            await api.Post(KeyedHeartbeat, Info(), ip: ip, serverKey: made.GetProperty("key").GetString());
            Assert.NotNull(await ListedAt(ip));

            await owner.Delete($"/api/admin/server-keys/{made.GetProperty("id").GetInt64()}");

            Assert.Null(await ListedAt(ip));
            // and the address and port are free for someone else, not held by a dead key
            Assert.Equal(HttpStatusCode.OK, (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Status);
        }

        // ---- the list

        [Fact]
        public async Task The_list_needs_a_player_token()
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Get(List)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Get(List, token: "not-a-token")).Status);
        }

        [Fact]
        public async Task The_list_filters_by_exact_version()
        {
            var ip = PublicIp();
            await api.Post(KeylessHeartbeat, Info(version: "9.9.9-test"), ip: ip);

            var matching = await Listed("?version=9.9.9-test");
            Assert.Contains(matching, s => s.GetProperty("address").GetString() == ip);
            Assert.All(matching, s => Assert.Equal("9.9.9-test", s.GetProperty("version").GetString()));
            Assert.DoesNotContain(await Listed("?version=9.9.8"), s => s.GetProperty("address").GetString() == ip);
        }

        // ---- the rate limit

        [Fact]
        public async Task Heartbeats_are_rate_limited_per_address()
        {
            var ip = PublicIp();
            // bad bodies still count: the limit is checked before the handler
            for (var i = 0; i < RateLimits.ServerBrowserPermitLimit; i++)
                await api.Post(KeylessHeartbeat, new { }, ip: ip);

            Assert.Equal(HttpStatusCode.TooManyRequests, (await api.Post(KeylessHeartbeat, Info(), ip: ip)).Status);
            Assert.Equal(HttpStatusCode.TooManyRequests, (await api.Post(KeylessRemove, new { gamePort = 7777 }, ip: ip)).Status);
        }

        [Fact]
        public void The_intervals_fit_together()
        {
            // three heartbeats can be missed before a listing is hidden, and a listing gets many rechecks
            // between its check going due and it being hidden for an old one
            Assert.Equal(TimeSpan.FromSeconds(90), ServerBrowserService.ListingTtl);
            Assert.True(ServerBrowserService.ListingTtl >= 3 * ServerBrowserService.HeartbeatInterval);
            Assert.True(ServerBrowserService.VerifiedTtl - ServerBrowserService.ReverifyAfter >= TimeSpan.FromMinutes(10));
        }
    }
}
