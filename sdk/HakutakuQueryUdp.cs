/*!************************************************************************
\file   HakutakuQueryUdp.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines HakutakuQueryUdp, the client SDK's only UDP code:
        it sends one HKQ ping to a game server's query port and waits for
        the pong, timing the round trip. Like HakutakuHttp it never throws;
        a timeout, a closed port and a platform without UDP sockets (WebGL)
        all come back as a HakutakuError.

        Called by HakutakuClientInstanceAPI's PingServer calls. The packet
        bytes are in HakutakuQueryProtocol.cs.
**************************************************************************/
#nullable enable

using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Hakutaku
{
    // What a pong said, plus how long it took.
    class PongWire
    {
        public double RoundTripMs;
        public int Players;
        public int MaxPlayers;
        public bool HasPassword;
    }

    static class HakutakuQueryUdp
    {
        public static async Task<HakutakuResult<PongWire>> PingAsync(string address, int port, TimeSpan timeout)
        {
            var endpoint = "udp://" + address + ":" + port;
            UdpClient? udp = null;
            try
            {
                if (!IPAddress.TryParse(address, out var ip))
                {
                    var found = await Dns.GetHostAddressesAsync(address).ConfigureAwait(false);
                    ip = found.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? found.FirstOrDefault();
                    if (ip == null) return HakutakuHttp.Fail<PongWire>(endpoint, HakutakuErrorCode.ConnectionError, "the address didn't resolve");
                }

                udp = new UdpClient(ip.AddressFamily);
                // connected, so only datagrams from that address and port are received
                udp.Connect(ip, port);

                var nonce = new byte[HakutakuQueryProtocol.NonceLength];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(nonce);
                var ping = HakutakuQueryProtocol.BuildPing(nonce);

                var clock = Stopwatch.StartNew();
                await udp.SendAsync(ping, ping.Length).ConfigureAwait(false);

                while (true)
                {
                    var remaining = timeout - clock.Elapsed;
                    if (remaining <= TimeSpan.Zero) return TimedOut(endpoint);

                    // netstandard2.1's ReceiveAsync takes no cancellation token, so it races a delay. the socket is
                    // closed in the finally, which ends the losing receive; its exception is observed so it never
                    // shows up as an unobserved task exception
                    var receive = udp.ReceiveAsync();
                    if (await Task.WhenAny(receive, Task.Delay(remaining)).ConfigureAwait(false) != receive)
                    {
                        _ = receive.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        return TimedOut(endpoint);
                    }

                    var reply = await receive.ConfigureAwait(false);
                    if (HakutakuQueryProtocol.TryReadPong(reply.Buffer, reply.Buffer.Length, nonce, out var players, out var max, out var password))
                    {
                        return new HakutakuResult<PongWire>
                        {
                            Result = new PongWire { RoundTripMs = clock.Elapsed.TotalMilliseconds, Players = players, MaxPlayers = max, HasPassword = password },
                        };
                    }
                    // anything else from that port is ignored until the time runs out
                }
            }
            catch (SocketException e)
            {
                // most often the port is closed: an icmp "port unreachable" came back
                return HakutakuHttp.Fail<PongWire>(endpoint, HakutakuErrorCode.ConnectionError, e.Message);
            }
            catch (Exception e) when (e is PlatformNotSupportedException || e is NotSupportedException)
            {
                return HakutakuHttp.Fail<PongWire>(endpoint, HakutakuErrorCode.ConnectionError, "UDP isn't available on this platform (WebGL can't ping servers)");
            }
            catch (Exception e)
            {
                return HakutakuHttp.Fail<PongWire>(endpoint, HakutakuErrorCode.ConnectionError, e.Message);
            }
            finally
            {
                udp?.Dispose();
            }
        }

        static HakutakuResult<PongWire> TimedOut(string endpoint) =>
            HakutakuHttp.Fail<PongWire>(endpoint, HakutakuErrorCode.Timeout, "the server's query port didn't answer in time");
    }
}
