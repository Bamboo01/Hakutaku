/*!************************************************************************
\file   BrowserChecks.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines BrowserChecks, the probe's server browser step.
        Against a server behind Caddy it checks that a forged
        X-Forwarded-For can't choose a listing's address (the browser's
        whole design rests on Caddy setting that header itself). Against a
        local server it lists a mock game server without a key, finds it in
        the list as a player, pings it over UDP, joins it with a join ticket
        (once, then again with the same ticket) and takes it down again.

        Run from Probe.cs. Uses the server SDK's HakutakuServerListing
        pieces and the client SDK's GetServerList and PingServers.
**************************************************************************/
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Hakutaku;
using Hakutaku.ClientModels;
using Hakutaku.ServerModels;

namespace simulator
{
    static class BrowserChecks
    {
        // from a documentation range, so it can never be anyone's real address
        const string ForgedAddress = "203.0.113.77";

        public static async Task RunAsync(string url, MockPlayer? player, Report report)
        {
            Report.Heading("Server browser");
            if (new Uri(url).IsLoopback)
            {
                await RoundTrip(url, player, report);
                Report.Note("Forged X-Forwarded-For check skipped: it only means something through Caddy.");
            }
            else
            {
                await ForgedForwardedFor(url, report);
                Report.Note("Listing round trip skipped: Hakutaku would ping this machine's query port, which would have to be forwarded.");
            }
        }

        // caddy sets X-Forwarded-For itself, so whatever a client sends in it is ignored. the heartbeat names a
        // query port nothing listens on, so it's refused, and the refusal says which address hakutaku saw
        static async Task ForgedForwardedFor(string url, Report report)
        {
            using var raw = new RawClient(url);
            var body = new { gamePort = 1, queryPort = FreePort(), name = "sim forged address", players = 0, maxPlayers = 1 };
            var (status, text) = await raw.SendAsync(HttpMethod.Post, "/api/browser/heartbeat", body,
                headers: new Dictionary<string, string> { ["X-Forwarded-For"] = ForgedAddress });

            var seen = AddressIn(text);
            report.Assert("stranger", "keyless heartbeat with a forged X-Forwarded-For uses the real address", seen != null && seen != ForgedAddress,
                $"HTTP {status}, address {seen ?? "(none)"}");

            // only if the query check is off on that server: don't leave the listing behind
            if (status == 200 && TokenIn(text) is string token)
                await raw.SendAsync(HttpMethod.Post, "/api/browser/remove", new { gamePort = 1, listingToken = token });
        }

        // needs the server to allow private addresses, as appsettings.Development.json does
        static async Task RoundTrip(string url, MockPlayer? player, Report report)
        {
            const string Who = "sim server";
            var server = new HakutakuServerInstanceAPI(url, null);
            using var responder = new HakutakuServerQueryResponder(0) { Players = 2, MaxPlayers = 8 };
            var gamePort = FreePort();
            var info = new ServerHeartbeatRequest
            {
                GamePort = gamePort, QueryPort = responder.Port, Name = "Simulator server", Map = "Probe",
                Players = 2, MaxPlayers = 8, Community = true,
            };

            var noKey = await server.SendServerHeartbeatAsync(new ServerHeartbeatRequest { GamePort = gamePort, QueryPort = responder.Port, Name = "x", MaxPlayers = 1 });
            report.Assert(Who, "SendServerHeartbeat (no key, not community) sends nothing", noKey.Error?.Error == HakutakuServerErrorCode.MissingServerKey, noKey.Error?.Error.ToString());

            var listed = await server.SendServerHeartbeatAsync(info);
            report.Assert(Who, "SendServerHeartbeat (community)", listed.Error == null, listed.Error?.GenerateErrorReport() ?? listed.Result!.Address);
            if (listed.Result == null)
            {
                if (listed.Error?.Error == HakutakuServerErrorCode.AddressNotPublic)
                    Report.Note("This server refuses loopback addresses: run it in Development (dotnet watch), or set ServerBrowser__AllowPrivateAddresses=true.");
                return;
            }
            report.Assert(Who, "  ...was pinged by Hakutaku before it was listed", responder.PingsAnswered >= 1, $"{responder.PingsAnswered} ping(s) answered");
            report.Assert(Who, "  ...and got a listing token", !string.IsNullOrEmpty(listed.Result.ListingToken), null);

            var stolen = await server.SendServerHeartbeatAsync(info);
            report.Assert(Who, "SendServerHeartbeat (without the token)", stolen.Error?.Error == HakutakuServerErrorCode.ListingOwned, stolen.Error?.Error.ToString() ?? "accepted");

            if (player != null)
            {
                var list = await player.Client.GetServerListAsync(new GetServerListRequest());
                var mine = list.Result?.Servers.FirstOrDefault(s => s.ListingId == listed.Result.ListingId);
                report.Check(player.Name, "GetServerList", Expect.Ok, list.Error, $"{list.Result?.Servers.Count ?? 0} server(s)");
                report.Assert(player.Name, "  ...includes the simulator's server", mine != null, mine?.Name);

                if (mine != null)
                {
                    var pinged = await player.Client.PingServersAsync(new PingServersRequest { Servers = [mine] });
                    var pong = pinged.Result!.Pings.GetValueOrDefault(mine.ListingId);
                    report.Assert(player.Name, "PingServers gets a pong with the live count", pong?.Players == 2,
                        pong == null ? "no answer" : $"{pong.RoundTripMs:0.0} ms, {pong.Players}/{pong.MaxPlayers}");

                    await JoinWithTicket(server, player, mine, gamePort, listed.Result.ListingToken!, report);
                }
            }

            var removed = await server.RemoveServerListingAsync(new RemoveServerListingRequest { GamePort = gamePort, Community = true, ListingToken = listed.Result.ListingToken });
            report.Assert(Who, "RemoveServerListing (with the token)", removed.Result?.Removed == true, removed.Error?.GenerateErrorReport());

            if (player != null)
            {
                var gone = await player.Client.GetJoinTicketAsync(new GetJoinTicketRequest { ListingId = listed.Result.ListingId });
                report.Assert(player.Name, "GetJoinTicket (for the removed server)", gone.Error?.Error == HakutakuErrorCode.ServerNotJoinable,
                    gone.Error?.Error.ToString() ?? "got a ticket");
            }
        }

        // the player gets a ticket for this listing and the server trades it for who they are, once. a ticket
        // for any official server is refused here, since this server has no key
        static async Task JoinWithTicket(HakutakuServerInstanceAPI server, MockPlayer player, ServerListing mine, int gamePort, string listingToken, Report report)
        {
            const string Who = "sim server";
            var ticket = await player.Client.GetJoinTicketAsync(new GetJoinTicketRequest { ListingId = mine.ListingId });
            report.Check(player.Name, "GetJoinTicket (for the simulator's server)", Expect.Ok, ticket.Error);
            if (ticket.Result == null) return;

            var redeem = new RedeemJoinTicketRequest { JoinTicket = ticket.Result.JoinTicket, GamePort = gamePort, Community = true, ListingToken = listingToken };
            var joined = await server.RedeemJoinTicketAsync(redeem);
            report.Assert(Who, "RedeemJoinTicket gets the player's id", joined.Result?.PlayerId == player.Client.authenticationContext.PlayerId,
                joined.Error?.GenerateErrorReport() ?? joined.Result!.PlayerId);

            var replayed = await server.RedeemJoinTicketAsync(redeem);
            report.Assert(Who, "RedeemJoinTicket (the same ticket again)", replayed.Error?.Error == HakutakuServerErrorCode.InvalidSessionTicket,
                replayed.Error?.Error.ToString() ?? "accepted");

            var official = await player.Client.GetJoinTicketAsync(new GetJoinTicketRequest { AnyOfficialServer = true });
            if (official.Result == null) return;
            var notOurs = await server.RedeemJoinTicketAsync(new RedeemJoinTicketRequest { JoinTicket = official.Result.JoinTicket, GamePort = gamePort, Community = true, ListingToken = listingToken });
            report.Assert(Who, "RedeemJoinTicket (a ticket for official servers only)", notOurs.Error?.Error == HakutakuServerErrorCode.InvalidSessionTicket,
                notOurs.Error?.Error.ToString() ?? "accepted");
        }

        // a port that was free a moment ago, so nothing answers on it
        static int FreePort()
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        }

        static string? AddressIn(string json) => Read(json, "address");
        static string? TokenIn(string json) => Read(json, "listingToken");

        static string? Read(string json, string property)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
