/*!************************************************************************
\file   HakutakuServerListingTests.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the tests for the server SDK's server browser
        calls: a server with a key uses the keyed routes and one without
        uses the public ones only when it asks to be a community server,
        each browser refusal gets its own error code, and
        HakutakuServerListing sends heartbeats, keeps the listing token,
        pushes changes soon after they happen and takes the listing down on
        Stop. Also join tickets on both sides: the client's GetJoinTicket
        and the server's RedeemJoinTicket (which route, what is sent, junk
        turned away without a call, and each refusal's error code).

        Tests sdk-server/HakutakuServerInstanceAPI.cs and
        HakutakuServerListing.cs against FakeHttpServer, so they need no
        database.
**************************************************************************/
using System.Collections.Concurrent;
using Hakutaku;
using Hakutaku.ClientModels;
using Hakutaku.ServerModels;
using Microsoft.AspNetCore.Http;
using server.Tests.Support;

namespace server.Tests
{
    public class HakutakuServerListingTests
    {
        static ServerHeartbeatRequest Info(bool community = false) =>
            new() { GamePort = 7777, QueryPort = 0, Name = "Test", MaxPlayers = 8, Community = community };

        static IResult Listed(string? token = null) =>
            Results.Json(new { id = 42, address = "203.0.113.9", official = token is null, listingToken = token, heartbeatSeconds = 30, queryReachable = true });

        [Fact]
        public async Task With_a_key_the_heartbeat_goes_to_the_keyed_route()
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ => Task.FromResult(Listed());

            var reply = await new HakutakuServerInstanceAPI(server.Url, "k").SendServerHeartbeatAsync(Info(community: true));

            Assert.Null(reply.Error);
            Assert.Equal(("42", "203.0.113.9", true), (reply.Result!.ListingId, reply.Result.Address, reply.Result.Official));
            var sent = server.LastGameServerRequest!.Value;
            Assert.Equal(("/api/server/browser/heartbeat", "k"), (sent.PathAndQuery, sent.ServerKey));
            Assert.Contains("\"gamePort\":7777", sent.Body);
        }

        [Fact]
        public async Task Without_a_key_nothing_is_sent_unless_it_asks_to_be_a_community_server()
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ => Task.FromResult(Listed("tok"));
            var sdk = new HakutakuServerInstanceAPI(server.Url, null);

            var refused = await sdk.SendServerHeartbeatAsync(Info());
            Assert.Equal(HakutakuServerErrorCode.MissingServerKey, refused.Error!.Error);
            Assert.Equal(0, server.Requests);

            var community = await sdk.SendServerHeartbeatAsync(Info(community: true));
            Assert.Null(community.Error);
            Assert.Equal("tok", community.Result!.ListingToken);
            Assert.Equal("/api/browser/heartbeat", server.LastGameServerRequest!.Value.PathAndQuery);
        }

        [Theory]
        [InlineData(422, "query_unreachable", HakutakuServerErrorCode.QueryPortUnreachable)]
        [InlineData(409, "listing_owned", HakutakuServerErrorCode.ListingOwned)]
        [InlineData(403, "keyless_disabled", HakutakuServerErrorCode.KeylessListingDisabled)]
        [InlineData(400, "address_not_public", HakutakuServerErrorCode.AddressNotPublic)]
        [InlineData(429, "too_many_listings", HakutakuServerErrorCode.TooManyRequests)]
        public async Task Each_refusal_has_its_own_code(int status, string code, HakutakuServerErrorCode expected)
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ => Task.FromResult(Results.Json(new { error = "no", code, address = "203.0.113.9" }, statusCode: status));

            var error = (await new HakutakuServerInstanceAPI(server.Url, "k").SendServerHeartbeatAsync(Info())).Error!;

            Assert.Equal(expected, error.Error);
            Assert.False(error.IsHakutakuUnavailable);
        }

        [Fact]
        public async Task The_listing_keeps_the_token_pushes_changes_and_removes_itself_on_stop()
        {
            await using var server = await FakeHttpServer.Start();
            var bodies = new ConcurrentQueue<(string Path, string Body)>();
            var heartbeats = 0;
            server.GameServerRoutes = _ =>
            {
                var sent = server.LastGameServerRequest!.Value;
                bodies.Enqueue((sent.PathAndQuery, sent.Body));
                if (sent.PathAndQuery.EndsWith("/remove")) return Task.FromResult(Results.Json(new { removed = true }));
                return Task.FromResult(Interlocked.Increment(ref heartbeats) == 1 ? Listed("the-token") : Listed());
            };

            var listing = new HakutakuServerListing(new HakutakuServerInstanceAPI(server.Url, null), Info(community: true));
            var errors = new ConcurrentQueue<HakutakuServerError>();
            listing.Error += errors.Enqueue;
            listing.Start();
            Assert.NotNull(listing.Responder);

            await WaitFor(() => heartbeats >= 1);
            listing.SetPlayers(5);
            // the update goes out once the 5 second gap since the first heartbeat is over, not 30 seconds later
            await WaitFor(() => heartbeats >= 2, TimeSpan.FromSeconds(10));
            Assert.Equal(5, listing.Responder!.Players);

            await listing.StopAsync();

            var sentAll = bodies.ToList();
            Assert.DoesNotContain("the-token", sentAll[0].Body);
            Assert.Contains("\"players\":5", sentAll[1].Body);
            Assert.Contains("\"listingToken\":\"the-token\"", sentAll[1].Body);
            Assert.Equal("/api/browser/remove", sentAll[^1].Path);
            Assert.Contains("\"listingToken\":\"the-token\"", sentAll[^1].Body);
            Assert.Empty(errors);
            Assert.Null(listing.Responder);
        }

        // ---- join tickets

        const string GoodTicket = "hkj_0123456789abcdef0123456789abcdef0123456789a";

        static IResult Redeemed() => Results.Json(new { playerId = "p-1", displayName = "Ann" });

        [Fact]
        public async Task A_keyed_redeem_sends_the_ticket_and_game_port_with_the_key()
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ => Task.FromResult(Redeemed());

            var reply = await new HakutakuServerInstanceAPI(server.Url, "k").RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = GoodTicket, GamePort = 7777 });

            Assert.Equal(("p-1", "Ann"), (reply.Result!.PlayerId, reply.Result.DisplayName));
            var sent = server.LastGameServerRequest!.Value;
            Assert.Equal(("/api/server/browser/join/redeem", "k"), (sent.PathAndQuery, sent.ServerKey));
            Assert.Contains("\"gamePort\":7777", sent.Body);
            Assert.Contains(GoodTicket, sent.Body);
        }

        [Fact]
        public async Task A_community_redeem_needs_its_port_and_token_and_junk_is_never_sent()
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ => Task.FromResult(Redeemed());
            var sdk = new HakutakuServerInstanceAPI(server.Url, null);

            Assert.Equal(HakutakuServerErrorCode.MissingServerKey,
                (await sdk.RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = GoodTicket, GamePort = 7777 })).Error!.Error);
            Assert.Equal(HakutakuServerErrorCode.NotListed,
                (await sdk.RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = GoodTicket, GamePort = 7777, Community = true })).Error!.Error);
            // a session token, say, which a player should never be sending
            Assert.Equal(HakutakuServerErrorCode.InvalidSessionTicket,
                (await sdk.RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = "a-session-token", GamePort = 7777, Community = true, ListingToken = "t" })).Error!.Error);
            Assert.Equal(0, server.Requests);

            var joined = await sdk.RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = GoodTicket, GamePort = 7777, Community = true, ListingToken = "t" });
            Assert.Null(joined.Error);
            var sent = server.LastGameServerRequest!.Value;
            Assert.Equal("/api/browser/join/redeem", sent.PathAndQuery);
            Assert.Contains("\"listingToken\":\"t\"", sent.Body);
        }

        [Theory]
        [InlineData(401, "invalid_ticket", HakutakuServerErrorCode.InvalidSessionTicket)]
        [InlineData(404, "not_listed", HakutakuServerErrorCode.NotListed)]
        [InlineData(409, "listing_owned", HakutakuServerErrorCode.ListingOwned)]
        [InlineData(401, null, HakutakuServerErrorCode.ServerKeyRejected)]
        public async Task Each_redeem_refusal_has_its_own_code(int status, string? code, HakutakuServerErrorCode expected)
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ => Task.FromResult(Results.Json(new { error = "no", code }, statusCode: status));

            var error = (await new HakutakuServerInstanceAPI(server.Url, "k").RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = GoodTicket })).Error!;

            Assert.Equal(expected, error.Error);
            // tried once: a ticket works once, so the sdk never retries
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public async Task The_listing_redeems_for_itself_once_it_is_listed()
        {
            await using var server = await FakeHttpServer.Start();
            server.GameServerRoutes = _ =>
                Task.FromResult(server.LastGameServerRequest!.Value.PathAndQuery.EndsWith("/join/redeem") ? Redeemed() : Listed("the-token"));
            var listing = new HakutakuServerListing(new HakutakuServerInstanceAPI(server.Url, null), Info(community: true));

            var early = await listing.RedeemJoinTicketAsync(GoodTicket);
            Assert.Equal(HakutakuServerErrorCode.NotListed, early.Error!.Error);

            var listed = new TaskCompletionSource();
            listing.Heartbeat += _ => listed.TrySetResult();
            listing.Start();
            await listed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var joined = await listing.RedeemJoinTicketAsync(GoodTicket);
            Assert.Equal("p-1", joined.Result!.PlayerId);
            var sent = server.LastGameServerRequest!.Value;
            Assert.Equal("/api/browser/join/redeem", sent.PathAndQuery);
            Assert.Contains("\"listingToken\":\"the-token\"", sent.Body);
            Assert.Contains("\"gamePort\":7777", sent.Body);
            await listing.StopAsync();
        }

        [Fact]
        public async Task GetJoinTicket_sends_one_target_and_says_when_a_server_left_the_list()
        {
            await using var server = await FakeHttpServer.Start();
            var client = new HakutakuClientInstanceAPI(new HakutakuApiSettings { ServerUrl = server.Url },
                new HakutakuAuthenticationContext { SessionTicket = "session" });

            var both = await client.GetJoinTicketAsync(new GetJoinTicketRequest { ListingId = "1", AnyOfficialServer = true });
            Assert.Equal(HakutakuErrorCode.InvalidParams, both.Error!.Error);
            Assert.Equal(0, server.Requests);

            server.GameServerRoutes = _ => Task.FromResult(Results.Json(new { joinTicket = GoodTicket, expiresAt = DateTime.UtcNow.AddMinutes(2) }));
            var got = await client.GetJoinTicketAsync(new GetJoinTicketRequest { ListingId = "42" });
            Assert.Equal(GoodTicket, got.Result!.JoinTicket);
            Assert.Equal("/api/browser/join", server.LastGameServerRequest!.Value.PathAndQuery);
            Assert.Contains("\"listingId\":42", server.LastGameServerRequest.Value.Body);

            server.GameServerRoutes = _ => Task.FromResult(Results.Json(new { error = "gone", code = "not_joinable" }, statusCode: 404));
            var gone = await client.GetJoinTicketAsync(new GetJoinTicketRequest { Address = "203.0.113.9", GamePort = 7777 });
            Assert.Equal(HakutakuErrorCode.ServerNotJoinable, gone.Error!.Error);
        }

        static async Task WaitFor(Func<bool> condition, TimeSpan? timeout = null)
        {
            var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
            while (!condition())
            {
                if (DateTime.UtcNow > until) throw new TimeoutException("the condition never came true");
                await Task.Delay(50);
            }
        }
    }
}
