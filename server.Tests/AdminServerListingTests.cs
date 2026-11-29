/*!************************************************************************
\file   AdminServerListingTests.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   30th November 2026
\brief  This file defines the integration tests for GET
        /api/admin/server-listings, the admin UI's Game servers page. Only
        an admin gets in. Every listing is there, hidden ones too, each with
        the reason it is hidden (no heartbeat, a revoked key, community
        servers off, a silent query port), an official one with its key's
        name, and the join tickets waiting on it. The settings and timings
        come with it, and a listing token never does.

        Runs against the real server through HakutakuFactory, with its fake
        UDP probe, and backdates listings with SQL. Tests
        ListServerListings.cs and ServerBrowserService.AdminView.
**************************************************************************/
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using server.Constants;
using server.Tests.Support;

namespace server.Tests
{
    [Trait("Category", "Integration")]
    public class AdminServerListingTests(HakutakuFactory app) : IClassFixture<HakutakuFactory>, IAsyncLifetime
    {
        const string Listings = "/api/admin/server-listings";
        const string KeylessHeartbeat = "/api/browser/heartbeat";
        const string KeyedHeartbeat = "/api/server/browser/heartbeat";

        readonly ApiClient admin = app.Api();
        readonly ApiClient api = app.Api();

        public Task InitializeAsync() => admin.LoginAdmin("admin", HakutakuFactory.OwnerPassword);

        public Task DisposeAsync() => Task.CompletedTask;

        // public addresses from the one documentation range the other browser tests don't use
        static int next;
        static string PublicIp()
        {
            var n = Interlocked.Increment(ref next);
            return $"192.0.2.{n & 255}";
        }

        static object Info(string name = "Admin view", int players = 2, string? token = null) =>
            new { gamePort = 7777, queryPort = 7778, name, map = "Docks", mode = "coop", version = "1.0", players, maxPlayers = 8, tags = new[] { "eu" }, listingToken = token };

        async Task<(string Ip, long Id, string Token)> Community(ApiClient? client = null)
        {
            var ip = PublicIp();
            var reply = await (client ?? api).Post(KeylessHeartbeat, Info(), ip: ip);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return (ip, reply.Json.GetProperty("id").GetInt64(), reply.Json.GetProperty("listingToken").GetString()!);
        }

        async Task<(long Id, string Key, string Name)> MakeKey()
        {
            var name = "admin-view-" + Guid.NewGuid().ToString("N")[..8];
            var reply = await admin.Post("/api/admin/server-keys", new { name });
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return (reply.Json.GetProperty("id").GetInt64(), reply.Json.GetProperty("key").GetString()!, name);
        }

        async Task<JsonElement> View(ApiClient? client = null)
        {
            var reply = await (client ?? admin).Get(Listings);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return reply.Json;
        }

        static JsonElement Row(JsonElement view, long id) =>
            view.GetProperty("listings").EnumerateArray().Single(l => l.GetProperty("id").GetInt64() == id);

        static string Status(JsonElement view, long id) => Row(view, id).GetProperty("status").GetString()!;

        [Fact]
        public async Task Only_an_admin_gets_in()
        {
            var guest = await api.RegisterGuest();

            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Get(Listings)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Get(Listings, token: guest.Token)).Status);
            var (_, key, _) = await MakeKey();
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Get(Listings, serverKey: key)).Status);
        }

        [Fact]
        public async Task A_community_listing_is_there_with_what_it_said_and_never_its_token()
        {
            var (ip, id, token) = await Community();

            var reply = await admin.Get(Listings);
            var row = Row(reply.Json, id);

            Assert.Equal("visible", row.GetProperty("status").GetString());
            Assert.Equal(ip, row.GetProperty("address").GetString());
            Assert.Equal((7777, 7778), (row.GetProperty("gamePort").GetInt32(), row.GetProperty("queryPort").GetInt32()));
            Assert.False(row.GetProperty("official").GetBoolean());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("serverKeyName").ValueKind);
            Assert.Equal(("Admin view", 2, 8), (row.GetProperty("name").GetString(), row.GetProperty("players").GetInt32(), row.GetProperty("maxPlayers").GetInt32()));
            Assert.Equal("eu", row.GetProperty("tags")[0].GetString());
            Assert.DoesNotContain(token, reply.Body);
            Assert.DoesNotContain("ownerToken", reply.Body, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task An_official_listing_has_its_key_name_and_says_when_the_key_is_revoked()
        {
            var (keyId, key, name) = await MakeKey();
            var ip = PublicIp();
            var id = (await api.Post(KeyedHeartbeat, Info(), ip: ip, serverKey: key)).Json.GetProperty("id").GetInt64();

            var row = Row(await View(), id);
            Assert.True(row.GetProperty("official").GetBoolean());
            Assert.Equal(keyId, row.GetProperty("serverKeyId").GetInt64());
            Assert.Equal(name, row.GetProperty("serverKeyName").GetString());
            Assert.Equal("visible", row.GetProperty("status").GetString());

            await admin.Delete($"/api/admin/server-keys/{keyId}");

            // still in the table, still with its key's name, but hidden and saying why
            row = Row(await View(), id);
            Assert.Equal("keyRevoked", row.GetProperty("status").GetString());
            Assert.Equal(name, row.GetProperty("serverKeyName").GetString());
        }

        [Fact]
        public async Task A_hidden_listing_says_why_and_comes_after_the_visible_ones()
        {
            var stale = await Community();
            var silent = await Community();
            var fine = await Community();
            await app.Run($"update server_listings set last_heartbeat_at = now() - interval '2 minutes' where id = {stale.Id}");
            await app.Run($"update server_listings set last_verified_at = now() - interval '26 minutes' where id = {silent.Id}");

            var view = await View();
            Assert.Equal("stale", Status(view, stale.Id));
            Assert.Equal("unverified", Status(view, silent.Id));
            Assert.Equal("visible", Status(view, fine.Id));

            var statuses = view.GetProperty("listings").EnumerateArray().Select(l => l.GetProperty("status").GetString()).ToList();
            var lastVisible = statuses.LastIndexOf("visible");
            var firstHidden = statuses.FindIndex(s => s != "visible");
            Assert.True(firstHidden == -1 || lastVisible < firstHidden);
        }

        [Fact]
        public async Task Join_tickets_waiting_are_counted_per_listing_and_for_any_official_server()
        {
            var (_, id, _) = await Community();
            var guest = await api.RegisterGuest();
            var before = (await View()).GetProperty("joinTickets");

            Assert.Equal(HttpStatusCode.OK, (await api.Post("/api/browser/join", new { listingId = id }, token: guest.Token)).Status);
            Assert.Equal(HttpStatusCode.OK, (await api.Post("/api/browser/join", new { anyOfficialServer = true }, token: guest.Token)).Status);

            var view = await View();
            Assert.Equal(1, Row(view, id).GetProperty("pendingJoinTickets").GetInt32());
            var tickets = view.GetProperty("joinTickets");
            Assert.Equal(before.GetProperty("pending").GetInt32() + 2, tickets.GetProperty("pending").GetInt32());
            Assert.Equal(before.GetProperty("anyOfficialServer").GetInt32() + 1, tickets.GetProperty("anyOfficialServer").GetInt32());

            // an expired one no longer counts
            await app.Run($"update join_tickets set expires_at = now() - interval '1 second' where listing_id = {id}");
            Assert.Equal(0, Row(await View(), id).GetProperty("pendingJoinTickets").GetInt32());
        }

        [Fact]
        public async Task The_settings_and_timings_come_with_it()
        {
            var view = await View();

            var settings = view.GetProperty("settings");
            Assert.True(settings.GetProperty("allowKeyless").GetBoolean());
            Assert.True(settings.GetProperty("verifyQueryPort").GetBoolean());
            Assert.False(settings.GetProperty("allowPrivateAddresses").GetBoolean());

            var timings = view.GetProperty("timings");
            Assert.Equal(30, timings.GetProperty("heartbeatSeconds").GetInt32());
            Assert.Equal(90, timings.GetProperty("listingTtlSeconds").GetInt32());
            Assert.Equal(600, timings.GetProperty("reverifyAfterSeconds").GetInt32());
            Assert.Equal(1500, timings.GetProperty("verifiedTtlSeconds").GetInt32());
            Assert.Equal(600, timings.GetProperty("deleteAfterSeconds").GetInt32());
        }

        [Fact]
        public async Task With_community_servers_turned_off_a_community_listing_says_so()
        {
            var (_, id, _) = await Community();

            // the same database, with AllowKeyless off
            await using var off = app.WithWebHostBuilder(b => b.UseSetting(ConfigKeys.BrowserAllowKeyless, "false"));
            var offAdmin = new ApiClient(off.CreateClient());
            await offAdmin.LoginAdmin("admin", HakutakuFactory.OwnerPassword);

            var view = await View(offAdmin);
            Assert.False(view.GetProperty("settings").GetProperty("allowKeyless").GetBoolean());
            Assert.Equal("communityOff", Status(view, id));
        }
    }
}
