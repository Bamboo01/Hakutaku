/*!************************************************************************
\file   ServerQueryTests.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the tests for HKQ, the server browser's UDP
        ping, and the rules a heartbeat is checked against. HKQ has two
        copies, Hakutaku's (server/Services/ServerQueryProbe.cs) and the
        SDKs' (sdk/HakutakuQueryProtocol.cs), so these run each against the
        other over real loopback sockets: the server SDK's responder answers
        both Hakutaku's probe and the client SDK's PingServer. They also
        check that a reply is never bigger than the request.

        Unit tests, no database. Tests ServerQueryPacket, UdpServerQueryProbe,
        ServerBrowserRules, HakutakuQueryProtocol, HakutakuServerQueryResponder
        and HakutakuClientInstanceAPI.PingServerAsync.
**************************************************************************/
using System.Net;
using System.Net.Sockets;
using Hakutaku;
using Hakutaku.ClientModels;
using server.Services;

namespace server.Tests
{
    public class ServerQueryTests
    {
        static readonly byte[] Nonce = [1, 2, 3, 4, 5, 6, 7, 8];

        // ---- the packets

        [Fact]
        public void A_pong_is_never_bigger_than_the_ping_so_the_port_cant_amplify()
        {
            Assert.Equal(32, ServerQueryPacket.BuildPing(Nonce).Length);
            Assert.Equal(32, HakutakuQueryProtocol.BuildPing(Nonce).Length);
            Assert.Equal(24, HakutakuQueryProtocol.BuildPong(Nonce, 1, 2, false).Length);
            Assert.True(HakutakuQueryProtocol.PongLength <= HakutakuQueryProtocol.PingLength);
        }

        [Fact]
        public void The_two_copies_read_each_others_packets()
        {
            var ping = ServerQueryPacket.BuildPing(Nonce);
            Assert.Equal(HakutakuQueryProtocol.BuildPing(Nonce), ping);
            Assert.True(HakutakuQueryProtocol.TryReadPing(ping, ping.Length, out var nonce));
            Assert.Equal(Nonce, nonce);

            var pong = HakutakuQueryProtocol.BuildPong(Nonce, 12, 300, true);
            Assert.True(ServerQueryPacket.TryReadPong(pong, Nonce, out var players, out var max));
            Assert.Equal((12, 300), (players, max));
            Assert.True(HakutakuQueryProtocol.TryReadPong(pong, pong.Length, Nonce, out _, out _, out var password));
            Assert.True(password);
        }

        [Fact]
        public void Anything_but_an_exact_ping_or_pong_is_dropped()
        {
            var ping = HakutakuQueryProtocol.BuildPing(Nonce);
            Assert.False(HakutakuQueryProtocol.TryReadPing(ping, 31, out _));
            var wrongMagic = (byte[])ping.Clone();
            wrongMagic[0] = (byte)'X';
            Assert.False(HakutakuQueryProtocol.TryReadPing(wrongMagic, 32, out _));
            var pongAsPing = new byte[32];
            Array.Copy(HakutakuQueryProtocol.BuildPong(Nonce, 0, 1, false), pongAsPing, 24);
            Assert.False(HakutakuQueryProtocol.TryReadPing(pongAsPing, 32, out _));

            // a pong for another ping's nonce doesn't count
            var pong = HakutakuQueryProtocol.BuildPong(Nonce, 1, 2, false);
            Assert.False(ServerQueryPacket.TryReadPong(pong, new byte[8], out _, out _));
            Assert.False(HakutakuQueryProtocol.TryReadPong(pong, pong.Length, new byte[8], out _, out _, out _));
        }

        // ---- over real sockets

        [Fact]
        public async Task The_responder_answers_hakutakus_probe_and_stops_when_disposed()
        {
            var probe = new UdpServerQueryProbe();
            int port;
            using (var responder = new HakutakuServerQueryResponder(0) { MaxPlayers = 8 })
            {
                port = responder.Port;
                Assert.Equal(ProbeResult.Answered, await probe.Probe(IPAddress.Loopback, port));
                Assert.Equal(1, responder.PingsAnswered);
            }

            Assert.Equal(ProbeResult.NoAnswer, await probe.Probe(IPAddress.Loopback, port));
        }

        [Fact]
        public async Task The_client_ping_gets_the_live_counts_and_a_round_trip()
        {
            using var responder = new HakutakuServerQueryResponder(0) { Players = 5, MaxPlayers = 10, HasPassword = true };
            var client = new HakutakuClientInstanceAPI();

            var reply = await client.PingServerAsync(new PingServerRequest { Address = "127.0.0.1", QueryPort = responder.Port });

            Assert.Null(reply.Error);
            Assert.Equal((5, 10, true), (reply.Result!.Players, reply.Result.MaxPlayers, reply.Result.HasPassword));
            Assert.True(reply.Result.RoundTripMs >= 0);

            responder.Players = 6;
            Assert.Equal(6, (await client.PingServerAsync(new PingServerRequest { Address = "127.0.0.1", QueryPort = responder.Port })).Result!.Players);
        }

        [Fact]
        public async Task The_responder_answers_ipv6_loopback_too()
        {
            using var responder = new HakutakuServerQueryResponder(0) { MaxPlayers = 2 };
            if (!Socket.OSSupportsIPv6) return;

            var reply = await new HakutakuClientInstanceAPI().PingServerAsync(new PingServerRequest { Address = "::1", QueryPort = responder.Port });
            Assert.Null(reply.Error);
        }

        [Fact]
        public async Task Garbage_on_the_query_port_gets_no_answer_and_doesnt_stop_the_responder()
        {
            using var responder = new HakutakuServerQueryResponder(0) { MaxPlayers = 2 };
            using (var junk = new UdpClient(AddressFamily.InterNetwork))
            {
                junk.Connect(IPAddress.Loopback, responder.Port);
                await junk.SendAsync(new byte[31]);
                await junk.SendAsync(new byte[500]);
                var receive = junk.ReceiveAsync();
                Assert.NotSame(receive, await Task.WhenAny(receive, Task.Delay(300)));
            }

            Assert.Equal(ProbeResult.Answered, await new UdpServerQueryProbe().Probe(IPAddress.Loopback, responder.Port));
        }

        [Fact]
        public async Task Pinging_a_port_with_nothing_on_it_fails_quickly()
        {
            int port;
            using (var free = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)free.Client.LocalEndPoint!).Port;

            var started = DateTime.UtcNow;
            var reply = await new HakutakuClientInstanceAPI().PingServerAsync(new PingServerRequest
            {
                Address = "127.0.0.1", QueryPort = port, Timeout = TimeSpan.FromMilliseconds(300),
            });

            Assert.NotNull(reply.Error);
            Assert.Contains(reply.Error!.Error, new[] { HakutakuErrorCode.Timeout, HakutakuErrorCode.ConnectionError });
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task Ping_servers_keeps_the_ones_that_answered_by_listing_id()
        {
            using var responder = new HakutakuServerQueryResponder(0) { Players = 1, MaxPlayers = 4 };
            int dead;
            using (var free = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) dead = ((IPEndPoint)free.Client.LocalEndPoint!).Port;

            var result = (await new HakutakuClientInstanceAPI().PingServersAsync(new PingServersRequest
            {
                Servers =
                [
                    new ServerListing { ListingId = "up", Address = "127.0.0.1", QueryPort = responder.Port },
                    new ServerListing { ListingId = "down", Address = "127.0.0.1", QueryPort = dead },
                ],
                Timeout = TimeSpan.FromMilliseconds(300),
            })).Result!;

            Assert.Equal(["up"], result.Pings.Keys);
            Assert.Equal(1, result.Pings["up"].Players);
        }

        // ---- the heartbeat rules

        [Theory]
        [InlineData("203.0.113.7", true)]
        [InlineData("8.8.8.8", true)]
        [InlineData("2001:db8::1", true)]
        [InlineData("127.0.0.1", false)]
        [InlineData("::1", false)]
        [InlineData("10.0.0.1", false)]
        [InlineData("172.16.0.1", false)]
        [InlineData("172.31.255.255", false)]
        [InlineData("172.32.0.1", true)]
        [InlineData("192.168.1.1", false)]
        [InlineData("100.64.0.1", false)]
        [InlineData("169.254.0.1", false)]
        [InlineData("0.0.0.0", false)]
        [InlineData("224.0.0.1", false)]
        [InlineData("fe80::1", false)]
        [InlineData("fd00::1", false)]
        [InlineData("::ffff:10.0.0.1", false)]
        [InlineData("::ffff:203.0.113.7", true)]
        public void Only_addresses_a_player_could_reach_are_public(string address, bool expected) =>
            Assert.Equal(expected, ServerBrowserRules.IsPublic(IPAddress.Parse(address)));

        [Fact]
        public void Mapped_ipv4_and_ipv6_loopback_are_stored_as_plain_ipv4()
        {
            Assert.Equal("203.0.113.7", ServerBrowserRules.Normalize(IPAddress.Parse("::ffff:203.0.113.7")).ToString());
            Assert.Equal("127.0.0.1", ServerBrowserRules.Normalize(IPAddress.IPv6Loopback).ToString());
            Assert.Equal("2001:db8::1", ServerBrowserRules.Normalize(IPAddress.Parse("2001:db8::1")).ToString());
        }

        [Fact]
        public void A_good_heartbeat_is_trimmed_and_its_tags_deduplicated()
        {
            Assert.True(ServerBrowserRules.TryReadInfo(7777, 7778, "  EU #1 ", null, " docks ", null, 0, 16, null, ["eu", "eu", "pvp"], out var info));
            Assert.Equal(("EU #1", "", "docks", "", false), (info!.Name, info.Map, info.Mode, info.Version, info.HasPassword));
            Assert.Equal(["eu", "pvp"], info.Tags);
        }

        [Fact]
        public void More_than_ten_tags_is_refused()
        {
            var tags = Enumerable.Range(0, 11).Select(i => "t" + i).ToList();
            Assert.False(ServerBrowserRules.TryReadInfo(7777, 7778, "x", null, null, null, 0, 1, null, tags, out _));
        }
    }
}
