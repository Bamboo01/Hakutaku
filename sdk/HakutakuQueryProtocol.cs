/*!************************************************************************
\file   HakutakuQueryProtocol.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines HakutakuQueryProtocol, the bytes of HKQ, the
        server browser's UDP ping. A ping is exactly 32 bytes and its pong
        exactly 24, so a reply is never bigger than the request and a game
        server's query port can't be used to amplify an attack. That is why
        it needs no challenge round trip, unlike Valve's A2S.

          ping  "HKQ1" | 0x01 | 8-byte nonce | zeros to 32 bytes
          pong  "HKQ1" | 0x81 | the ping's nonce | players u16 LE |
                maxPlayers u16 LE | flags (bit 0: password) | zeros to 24

        Compiled into both SDKs (sdk-server links it). Hakutaku's own copy
        is server/Services/ServerQueryProbe.cs; a test runs one against the
        other so they stay in step.
**************************************************************************/
#nullable enable

using System;

namespace Hakutaku
{
    static class HakutakuQueryProtocol
    {
        public const int PingLength = 32;
        public const int PongLength = 24;
        public const int NonceLength = 8;
        const byte PingType = 0x01;
        const byte PongType = 0x81;
        const byte PasswordFlag = 0x01;

        static readonly byte[] Magic = { (byte)'H', (byte)'K', (byte)'Q', (byte)'1' };

        public static byte[] BuildPing(byte[] nonce)
        {
            var packet = new byte[PingLength];
            Buffer.BlockCopy(Magic, 0, packet, 0, Magic.Length);
            packet[4] = PingType;
            Buffer.BlockCopy(nonce, 0, packet, 5, NonceLength);
            return packet;
        }

        // only exactly 32 bytes with the magic and the ping type count, so stray traffic on the port is dropped
        public static bool TryReadPing(byte[] packet, int length, out byte[] nonce)
        {
            nonce = Array.Empty<byte>();
            if (length != PingLength || !HasMagic(packet) || packet[4] != PingType) return false;
            nonce = new byte[NonceLength];
            Buffer.BlockCopy(packet, 5, nonce, 0, NonceLength);
            return true;
        }

        // counts above 65535 are sent as 65535 (the server never lists more than 1024 anyway)
        public static byte[] BuildPong(byte[] nonce, int players, int maxPlayers, bool hasPassword)
        {
            var packet = new byte[PongLength];
            Buffer.BlockCopy(Magic, 0, packet, 0, Magic.Length);
            packet[4] = PongType;
            Buffer.BlockCopy(nonce, 0, packet, 5, NonceLength);
            WriteUInt16(packet, 13, players);
            WriteUInt16(packet, 15, maxPlayers);
            packet[17] = hasPassword ? PasswordFlag : (byte)0;
            return packet;
        }

        // only a pong carrying this ping's nonce counts, so a late answer to an earlier ping isn't taken for this one
        public static bool TryReadPong(byte[] packet, int length, byte[] nonce, out int players, out int maxPlayers, out bool hasPassword)
        {
            players = maxPlayers = 0;
            hasPassword = false;
            if (length != PongLength || !HasMagic(packet) || packet[4] != PongType) return false;
            for (var i = 0; i < NonceLength; i++)
                if (packet[5 + i] != nonce[i]) return false;
            players = packet[13] | (packet[14] << 8);
            maxPlayers = packet[15] | (packet[16] << 8);
            hasPassword = (packet[17] & PasswordFlag) != 0;
            return true;
        }

        static bool HasMagic(byte[] packet)
        {
            for (var i = 0; i < Magic.Length; i++)
                if (packet[i] != Magic[i]) return false;
            return true;
        }

        static void WriteUInt16(byte[] packet, int offset, int value)
        {
            var clamped = value < 0 ? 0 : value > ushort.MaxValue ? ushort.MaxValue : value;
            packet[offset] = (byte)(clamped & 0xFF);
            packet[offset + 1] = (byte)(clamped >> 8);
        }
    }
}
