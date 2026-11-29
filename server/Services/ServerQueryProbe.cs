/*!************************************************************************
\file   ServerQueryProbe.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the HKQ ping that Hakutaku sends to a game
        server's query port before listing it, and UdpServerQueryProbe,
        which sends it. HKQ is the server browser's tiny UDP protocol: a
        32-byte ping that gets a 24-byte pong, so a reply is never bigger
        than the request and a query port can't be used to amplify an
        attack. At most 32 probes run at once, each on its own connected
        socket, so only the address and port being checked can answer it.

        ServerQueryPacket must stay in step with sdk/HakutakuQueryProtocol.cs
        (a test runs one against the other). Used by ServerBrowserService;
        the tests swap in a fake IServerQueryProbe.
**************************************************************************/
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace server.Services
{
    // the bytes of an HKQ ping and pong. see the file header and sdk/HakutakuQueryProtocol.cs
    internal static class ServerQueryPacket
    {
        public const int PingLength = 32;
        public const int PongLength = 24;
        public const int NonceLength = 8;
        public const byte PingType = 0x01;
        public const byte PongType = 0x81;
        static ReadOnlySpan<byte> Magic => "HKQ1"u8;

        // "HKQ1" | 0x01 | 8-byte nonce | zeros to 32 bytes
        public static byte[] BuildPing(ReadOnlySpan<byte> nonce)
        {
            var packet = new byte[PingLength];
            Magic.CopyTo(packet);
            packet[4] = PingType;
            nonce.CopyTo(packet.AsSpan(5, NonceLength));
            return packet;
        }

        // "HKQ1" | 0x81 | the ping's nonce | players u16 LE | maxPlayers u16 LE | flags | zeros to 24 bytes
        public static bool TryReadPong(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> nonce, out int players, out int maxPlayers)
        {
            players = maxPlayers = 0;
            if (packet.Length != PongLength || !packet[..4].SequenceEqual(Magic) || packet[4] != PongType
                || !packet.Slice(5, NonceLength).SequenceEqual(nonce))
                return false;
            players = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(13, 2));
            maxPlayers = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(15, 2));
            return true;
        }
    }

    public enum ProbeResult
    {
        // the query port sent back a pong with our nonce
        Answered,
        // no pong in time, or the port is closed
        NoAnswer,
        // too many probes are already running; the caller answers 503
        Busy,
    }

    public interface IServerQueryProbe
    {
        Task<ProbeResult> Probe(IPAddress address, int port, CancellationToken cancellationToken = default);
    }

    // a singleton: the limit on probes running at once is for the whole app
    public sealed class UdpServerQueryProbe : IServerQueryProbe
    {
        // each probe waits this long for a pong, and tries twice, since one udp packet can simply get lost
        static readonly TimeSpan WaitPerTry = TimeSpan.FromSeconds(1);
        const int Tries = 2;

        // a dead port costs a probe 2 seconds. capped so a burst of them can't pile up
        const int MaxConcurrent = 32;
        readonly SemaphoreSlim slots = new(MaxConcurrent, MaxConcurrent);

        public async Task<ProbeResult> Probe(IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            if (!await slots.WaitAsync(0, cancellationToken)) return ProbeResult.Busy;
            try
            {
                using var udp = new UdpClient(address.AddressFamily);
                // connected, so the os only hands us datagrams from exactly this address and port
                udp.Connect(address, port);

                for (var attempt = 0; attempt < Tries; attempt++)
                {
                    var nonce = RandomNumberGenerator.GetBytes(ServerQueryPacket.NonceLength);
                    await udp.SendAsync(ServerQueryPacket.BuildPing(nonce), cancellationToken);

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(WaitPerTry);
                    try
                    {
                        while (true)
                        {
                            var reply = await udp.ReceiveAsync(timeout.Token);
                            if (ServerQueryPacket.TryReadPong(reply.Buffer, nonce, out _, out _)) return ProbeResult.Answered;
                            // anything else from that port (an old pong, garbage) is ignored until the wait runs out
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // no pong this try
                    }
                    catch (SocketException)
                    {
                        // the port is closed (an icmp unreachable came back) or the address can't be reached
                        return ProbeResult.NoAnswer;
                    }
                }
                return ProbeResult.NoAnswer;
            }
            catch (SocketException)
            {
                return ProbeResult.NoAnswer;
            }
            finally
            {
                slots.Release();
            }
        }
    }
}
