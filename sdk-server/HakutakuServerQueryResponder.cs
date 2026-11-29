#nullable enable

using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace Hakutaku
{
    // Answers HKQ pings on the game server's query port, like a Source server answering A2S. Hakutaku pings
    // it before listing the server, and every player's browser pings it for their latency and a live player
    // count. Set Players (and the rest) as they change; they are read on the responder's own thread.
    //
    //   using var responder = new HakutakuServerQueryResponder(7778) { MaxPlayers = 16 };
    //   responder.Players = connectedCount;
    //
    // A pong (24 bytes) is never bigger than the ping (32), so the port can't amplify an attack and needs no
    // rate limit. HakutakuServerListing makes one of these for you.
    public sealed class HakutakuServerQueryResponder : IDisposable
    {
        // the port really bound, which is the one asked for unless that was 0 (any free port)
        public readonly int Port;

        int players;
        int maxPlayers;
        int hasPassword;
        long pingsAnswered;
        volatile bool stopping;

        readonly UdpClient udp;
        readonly Thread thread;

        public int Players
        {
            get => Volatile.Read(ref players);
            set => Volatile.Write(ref players, value);
        }

        public int MaxPlayers
        {
            get => Volatile.Read(ref maxPlayers);
            set => Volatile.Write(ref maxPlayers, value);
        }

        public bool HasPassword
        {
            get => Volatile.Read(ref hasPassword) != 0;
            set => Volatile.Write(ref hasPassword, value ? 1 : 0);
        }

        // how many pings have been answered, for a server's own status output
        public long PingsAnswered => Interlocked.Read(ref pingsAnswered);

        // Binds the port on every address, IPv4 and IPv6, and starts answering. Throws SocketException if the
        // port is taken.
        public HakutakuServerQueryResponder(int port)
        {
            udp = Bind(port);
            Port = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
            IgnoreConnectionResets(udp);

            thread = new Thread(Run) { IsBackground = true, Name = "Hakutaku query responder" };
            thread.Start();
        }

        public void Dispose()
        {
            if (stopping) return;
            stopping = true;
            // closing the socket ends the blocking Receive on the responder's thread
            udp.Close();
            thread.Join(TimeSpan.FromSeconds(1));
        }

        void Run()
        {
            while (!stopping)
            {
                byte[] packet;
                var from = new IPEndPoint(IPAddress.IPv6Any, 0);
                try
                {
                    packet = udp.Receive(ref from);
                }
                catch (SocketException)
                {
                    // on windows a send to a client that has since gone (its port closed) makes the next receive
                    // throw 10054. that must never stop the responder, so anything but stopping just carries on
                    if (stopping) return;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                if (!HakutakuQueryProtocol.TryReadPing(packet, packet.Length, out var nonce)) continue;

                var pong = HakutakuQueryProtocol.BuildPong(nonce, Players, MaxPlayers, HasPassword);
                try
                {
                    udp.Send(pong, pong.Length, from);
                    Interlocked.Increment(ref pingsAnswered);
                }
                catch (SocketException)
                {
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        // dual-stack where the os allows it, so a ping from 127.0.0.1 and one from ::1 are both answered,
        // otherwise ipv4 only
        static UdpClient Bind(int port)
        {
            UdpClient? dual = null;
            try
            {
                dual = new UdpClient(AddressFamily.InterNetworkV6);
                dual.Client.DualMode = true;
                dual.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                return dual;
            }
            catch (Exception e) when (e is NotSupportedException || e is PlatformNotSupportedException
                || (e is SocketException s && s.SocketErrorCode != SocketError.AddressAlreadyInUse))
            {
                dual?.Dispose();
                return new UdpClient(new IPEndPoint(IPAddress.Any, port));
            }
        }

        // windows reports an icmp "port unreachable" from an earlier send as an error on the next receive
        // (WSAECONNRESET). this turns that off; the catch in Run is there for where it can't be
        static void IgnoreConnectionResets(UdpClient client)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            try
            {
                const int SioUdpConnReset = unchecked((int)0x9800000C);
                client.Client.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch (Exception)
            {
            }
        }
    }
}
