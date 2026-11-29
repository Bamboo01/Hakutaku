/*!************************************************************************
\file   JoinTicketLimiter.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   29th November 2026
\brief  This file defines JoinTicketLimiter, which caps how many join
        tickets one player can ask for in a minute. It counts per player,
        not per IP, so a room of players behind one shared IP joining at
        the same map change don't use up each other's allowance. It is the
        real bound on how fast the join_tickets table can grow.

        Used by GetJoinTicket.cs. The numbers are in RateLimits.cs.
**************************************************************************/
using Microsoft.Extensions.Caching.Memory;
using server.Constants;

namespace server.Services
{
    // the same fixed window as DisplayNameLimiter, counted once the token is checked. in memory, so a restart
    // forgets the counts, which is fine for abuse control
    public class JoinTicketLimiter(IMemoryCache cache)
    {
        sealed class Counter
        {
            public int Count;
        }

        // true if this player may have another ticket now. refused asks count too
        public bool TryTake(Guid playerId)
        {
            var counter = cache.GetOrCreate($"join-ticket:{playerId}", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = RateLimits.Window;
                return new Counter();
            })!;
            return Interlocked.Increment(ref counter.Count) <= RateLimits.JoinTicketsPerPlayer;
        }
    }
}
