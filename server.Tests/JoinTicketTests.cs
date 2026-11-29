/*!************************************************************************
\file   JoinTicketTests.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   29th November 2026
\brief  This file defines the integration tests for join tickets: getting
        one needs a session and a server players can see, it is redeemed
        once and only by that listing's owner (or, for one asked for any
        official server, by any server key), a problem with the server's
        own listing is told apart from a bad ticket and doesn't use the
        ticket up, and expiry, a revoked session, a takeover, a removed
        listing or a newer ticket each make it worthless.

        Runs against the real server through HakutakuFactory, with its fake
        UDP probe. Tests Endpoints/Browser and JoinTicketService.
**************************************************************************/
using System.Net;
using server.Constants;
using server.Tests.Support;

namespace server.Tests
{
    [Trait("Category", "Integration")]
    public class JoinTicketTests(HakutakuFactory app) : IClassFixture<HakutakuFactory>
    {
        const string KeylessHeartbeat = "/api/browser/heartbeat";
        const string KeyedHeartbeat = "/api/server/browser/heartbeat";
        const string Join = "/api/browser/join";
        const string KeylessRedeem = "/api/browser/join/redeem";
        const string KeyedRedeem = "/api/server/browser/join/redeem";

        readonly ApiClient api = app.Api();

        // public addresses from another documentation range than ServerBrowserTests uses, so the two never
        // share a listing or a rate limit
        static int next;
        static string PublicIp()
        {
            var n = Interlocked.Increment(ref next);
            return $"198.51.100.{n & 255}";
        }

        static object Info(int gamePort = 7777, string? token = null) =>
            new { gamePort, queryPort = 7778, name = "Join test", players = 0, maxPlayers = 8, listingToken = token };

        // a community server at a fresh address: its address, listing id and listing token
        async Task<(string Ip, long Id, string Token)> Community(int gamePort = 7777)
        {
            var ip = PublicIp();
            var reply = await api.Post(KeylessHeartbeat, Info(gamePort), ip: ip);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return (ip, reply.Json.GetProperty("id").GetInt64(), reply.Json.GetProperty("listingToken").GetString()!);
        }

        async Task<string> MakeKey()
        {
            var owner = app.Api();
            await owner.LoginAdmin("admin", HakutakuFactory.OwnerPassword);
            var reply = await owner.Post("/api/admin/server-keys", new { name = "join-" + Guid.NewGuid().ToString("N")[..8] });
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            return reply.Json.GetProperty("key").GetString()!;
        }

        async Task<string> Ticket(Guest guest, object target)
        {
            var reply = await api.Post(Join, target, token: guest.Token);
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            var ticket = reply.Json.GetProperty("joinTicket").GetString()!;
            Assert.StartsWith(Limits.JoinTicketPrefix, ticket);
            return ticket;
        }

        Task<Reply> RedeemCommunity(string ip, string token, string ticket, int gamePort = 7777) =>
            api.Post(KeylessRedeem, new { joinTicket = ticket, gamePort, listingToken = token }, ip: ip);

        Task<Reply> RedeemKeyed(string ip, string key, string ticket, int? gamePort = 7777) =>
            api.Post(KeyedRedeem, new { joinTicket = ticket, gamePort }, ip: ip, serverKey: key);

        static string Code(Reply reply) => reply.Json.GetProperty("code").GetString()!;

        static void AssertJoined(Reply reply, Guest guest)
        {
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            Assert.Equal(guest.Id, reply.Json.GetProperty("playerId").GetGuid());
        }

        static void AssertBadTicket(Reply reply)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
            Assert.Equal("invalid_ticket", Code(reply));
        }

        Task<long> TicketCount(long listingId) => app.Scalar<long>($"select count(*) from join_tickets where listing_id = {listingId}");

        // ---- getting one

        [Fact]
        public async Task Getting_a_ticket_needs_a_session_and_exactly_one_target()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();

            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Post(Join, new { listingId = server.Id })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await api.Post(Join, new { }, token: guest.Token)).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await api.Post(Join, new { listingId = server.Id, anyOfficialServer = true }, token: guest.Token)).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await api.Post(Join, new { address = server.Ip }, token: guest.Token)).Status);
        }

        [Fact]
        public async Task A_server_players_cant_see_is_not_joinable()
        {
            var guest = await api.RegisterGuest();
            var unknown = await api.Post(Join, new { listingId = long.MaxValue }, token: guest.Token);
            Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
            Assert.Equal("not_joinable", Code(unknown));

            var server = await Community();
            await app.Run($"update server_listings set last_heartbeat_at = now() - interval '91 seconds' where id = {server.Id}");
            var stale = await api.Post(Join, new { listingId = server.Id }, token: guest.Token);
            Assert.Equal(HttpStatusCode.NotFound, stale.Status);
            Assert.Equal("not_joinable", Code(stale));
        }

        [Fact]
        public async Task A_ticket_can_be_had_by_address_and_game_port_too()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();

            // in the ipv4-mapped form too, which is stored as plain ipv4
            var ticket = await Ticket(guest, new { address = "::ffff:" + server.Ip, gamePort = 7777 });

            AssertJoined(await RedeemCommunity(server.Ip, server.Token, ticket), guest);
        }

        [Fact]
        public async Task Asking_again_replaces_the_earlier_ticket_for_that_server()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var first = await Ticket(guest, new { listingId = server.Id });
            var second = await Ticket(guest, new { listingId = server.Id });

            Assert.Equal(1L, await TicketCount(server.Id));
            AssertBadTicket(await RedeemCommunity(server.Ip, server.Token, first));
            AssertJoined(await RedeemCommunity(server.Ip, server.Token, second), guest);
        }

        [Fact]
        public async Task Tickets_are_limited_per_player()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            // each from its own address (ApiClient's default), so only the per-player count can refuse
            for (var i = 0; i < RateLimits.JoinTicketsPerPlayer; i++)
                Assert.Equal(HttpStatusCode.OK, (await api.Post(Join, new { listingId = server.Id }, token: guest.Token)).Status);

            Assert.Equal(HttpStatusCode.TooManyRequests, (await api.Post(Join, new { listingId = server.Id }, token: guest.Token)).Status);
            // another player isn't affected
            var other = await api.RegisterGuest();
            Assert.Equal(HttpStatusCode.OK, (await api.Post(Join, new { listingId = server.Id }, token: other.Token)).Status);
        }

        // ---- redeeming

        [Fact]
        public async Task A_ticket_works_once_and_only_on_its_own_server()
        {
            var mine = await Community();
            var other = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = mine.Id });

            AssertBadTicket(await RedeemCommunity(other.Ip, other.Token, ticket));
            AssertJoined(await RedeemCommunity(mine.Ip, mine.Token, ticket), guest);
            AssertBadTicket(await RedeemCommunity(mine.Ip, mine.Token, ticket));
        }

        [Fact]
        public async Task Two_servers_redeeming_one_ticket_at_once_only_one_wins()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = server.Id });

            var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RedeemCommunity(server.Ip, server.Token, ticket)));

            Assert.Equal(1, replies.Count(r => r.Status == HttpStatusCode.OK));
            Assert.All(replies.Where(r => r.Status != HttpStatusCode.OK), AssertBadTicket);
        }

        [Fact]
        public async Task A_problem_with_the_servers_own_listing_comes_first_and_doesnt_use_the_ticket_up()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = server.Id });

            var noListing = await RedeemCommunity(server.Ip, server.Token, ticket, gamePort: 9000);
            Assert.Equal(HttpStatusCode.NotFound, noListing.Status);
            Assert.Equal("not_listed", Code(noListing));

            var wrongToken = await RedeemCommunity(server.Ip, "not-the-token", ticket);
            Assert.Equal(HttpStatusCode.Conflict, wrongToken.Status);
            Assert.Equal("listing_owned", Code(wrongToken));

            var noPort = await api.Post(KeylessRedeem, new { joinTicket = ticket, listingToken = server.Token }, ip: server.Ip);
            Assert.Equal(HttpStatusCode.BadRequest, noPort.Status);

            AssertJoined(await RedeemCommunity(server.Ip, server.Token, ticket), guest);
        }

        [Fact]
        public async Task An_expired_ticket_is_refused()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = server.Id });
            await app.Run($"update join_tickets set expires_at = now() - interval '1 second' where listing_id = {server.Id}");

            AssertBadTicket(await RedeemCommunity(server.Ip, server.Token, ticket));
        }

        [Fact]
        public async Task A_revoked_session_takes_its_tickets_with_it()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = server.Id });
            await app.Run($"update player_sessions set revoked_at = now() where player_id = '{guest.Id}'");

            AssertBadTicket(await RedeemCommunity(server.Ip, server.Token, ticket));
        }

        [Fact]
        public async Task Junk_is_a_bad_ticket()
        {
            var server = await Community();
            AssertBadTicket(await RedeemCommunity(server.Ip, server.Token, "not-a-ticket"));
            AssertBadTicket(await RedeemCommunity(server.Ip, server.Token, Limits.JoinTicketPrefix + "made-up"));
            AssertBadTicket(await RedeemCommunity(server.Ip, server.Token, Limits.JoinTicketPrefix + new string('a', Limits.JoinTicketMaxLength)));
        }

        // ---- a listing changing hands, or going

        [Fact]
        public async Task A_key_taking_over_a_community_listing_doesnt_get_its_tickets()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = server.Id });
            var key = await MakeKey();

            var takeover = await api.Post(KeyedHeartbeat, Info(), ip: server.Ip, serverKey: key);
            Assert.Equal(HttpStatusCode.OK, takeover.Status);
            Assert.Equal(server.Id, takeover.Json.GetProperty("id").GetInt64());

            Assert.Equal(0L, await TicketCount(server.Id));
            AssertBadTicket(await RedeemKeyed(server.Ip, key, ticket));
        }

        [Fact]
        public async Task A_stale_listing_taken_by_a_new_owner_doesnt_get_its_tickets()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = server.Id });
            await app.Run($"update server_listings set last_heartbeat_at = now() - interval '91 seconds' where id = {server.Id}");

            var newOwner = await api.Post(KeylessHeartbeat, Info(), ip: server.Ip);
            Assert.Equal(HttpStatusCode.OK, newOwner.Status);
            var newToken = newOwner.Json.GetProperty("listingToken").GetString()!;

            AssertBadTicket(await RedeemCommunity(server.Ip, newToken, ticket));
        }

        [Fact]
        public async Task Removing_a_listing_removes_its_tickets()
        {
            var server = await Community();
            var guest = await api.RegisterGuest();
            await Ticket(guest, new { listingId = server.Id });
            Assert.Equal(1L, await TicketCount(server.Id));

            var removed = await api.Post("/api/browser/remove", new { gamePort = 7777, listingToken = server.Token }, ip: server.Ip);
            Assert.Equal(HttpStatusCode.OK, removed.Status);

            Assert.Equal(0L, await TicketCount(server.Id));
        }

        // ---- official servers

        [Fact]
        public async Task An_official_ticket_works_on_any_keyed_server_and_never_on_a_community_one()
        {
            var key = await MakeKey();
            var ip = PublicIp();
            var guest = await api.RegisterGuest();
            var community = await Community();

            var forCommunity = await Ticket(guest, new { anyOfficialServer = true });
            AssertBadTicket(await RedeemCommunity(community.Ip, community.Token, forCommunity));

            // a keyed server that isn't listed leaves out the game port
            AssertJoined(await RedeemKeyed(ip, key, await Ticket(guest, new { anyOfficialServer = true }), gamePort: null), guest);

            // and a listed one accepts it as well as its own listing's
            var listed = await api.Post(KeyedHeartbeat, Info(), ip: ip, serverKey: key);
            Assert.Equal(HttpStatusCode.OK, listed.Status);
            AssertJoined(await RedeemKeyed(ip, key, await Ticket(guest, new { anyOfficialServer = true })), guest);
            AssertJoined(await RedeemKeyed(ip, key, await Ticket(guest, new { listingId = listed.Json.GetProperty("id").GetInt64() })), guest);
        }

        [Fact]
        public async Task A_keyed_server_only_redeems_for_its_own_listing()
        {
            var first = await MakeKey();
            var second = await MakeKey();
            var ip = PublicIp();
            var listed = await api.Post(KeyedHeartbeat, Info(), ip: ip, serverKey: first);
            var guest = await api.RegisterGuest();
            var ticket = await Ticket(guest, new { listingId = listed.Json.GetProperty("id").GetInt64() });

            // the second key at the same address claiming the first key's game port
            var claimed = await RedeemKeyed(ip, second, ticket);
            Assert.Equal(HttpStatusCode.Conflict, claimed.Status);
            // and with no game port, it only gets official tickets
            AssertBadTicket(await RedeemKeyed(ip, second, ticket, gamePort: null));
            // the keyed route still needs a key at all
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Post(KeyedRedeem, new { joinTicket = ticket, gamePort = 7777 }, ip: ip)).Status);

            AssertJoined(await RedeemKeyed(ip, first, ticket), guest);
        }
    }
}
