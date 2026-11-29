/*!************************************************************************
\file   FakeServerQueryProbe.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines FakeServerQueryProbe, which HakutakuFactory puts
        in place of the real UDP probe. The integration tests send their
        heartbeats from made-up addresses that nothing answers on, so this
        answers every probe unless the test marked that address and port as
        dead, and counts the probes so a test can check when one was sent.

        Used through HakutakuFactory.Probe. The real UdpServerQueryProbe is
        tested on loopback in ServerQueryTests.cs.
**************************************************************************/
using System.Collections.Concurrent;
using System.Net;
using server.Services;

namespace server.Tests.Support
{
    public sealed class FakeServerQueryProbe : IServerQueryProbe
    {
        readonly ConcurrentDictionary<(string, int), bool> dead = new();
        readonly ConcurrentDictionary<(string, int), int> sent = new();

        public void Kill(string address, int port) => dead[(address, port)] = true;
        public void Revive(string address, int port) => dead.TryRemove((address, port), out _);

        public int ProbesSentTo(string address, int port) => sent.TryGetValue((address, port), out var n) ? n : 0;

        public Task<ProbeResult> Probe(IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            var at = (address.ToString(), port);
            sent.AddOrUpdate(at, 1, (_, n) => n + 1);
            return Task.FromResult(dead.ContainsKey(at) ? ProbeResult.NoAnswer : ProbeResult.Answered);
        }
    }
}
