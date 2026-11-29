#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hakutaku.ServerModels;

namespace Hakutaku
{
    // Keeps a game server in the server browser: answers pings on the query port, sends a heartbeat every
    // 30 seconds (and soon after the info changes), keeps a community listing's token, redeems players' join
    // tickets for this listing (RedeemJoinTicketAsync), and takes the listing down on Stop. Errors are reported, never thrown, and a failing heartbeat is simply tried again
    // next time, so a Hakutaku outage only means the server drops off the list until it's back.
    //
    //   var listing = new HakutakuServerListing(server, new ServerHeartbeatRequest
    //   {
    //       GamePort = 7777, QueryPort = 7778, Name = "EU #1", MaxPlayers = 16,
    //   });
    //   listing.Error += e => Debug.LogWarning(e.GenerateErrorReport());
    //   listing.Start();
    //   ...
    //   listing.SetPlayers(connectedCount);
    //   ...
    //   await listing.StopAsync();
    //
    // Heartbeat and Error are raised on the SynchronizationContext Start was called on (Unity's main thread
    // when Start is called from a MonoBehaviour), or on the thread pool if there was none.
    public sealed class HakutakuServerListing : IDisposable
    {
        // the soonest a changed info is sent after the last heartbeat, so a busy server can't use up its
        // address's rate limit (60 a minute) with player-count changes
        public static readonly TimeSpan MinUpdateGap = TimeSpan.FromSeconds(5);
        static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);

        public event Action<ServerHeartbeatResult>? Heartbeat;
        public event Action<HakutakuServerError>? Error;

        readonly HakutakuServerInstanceAPI api;
        readonly ServerHeartbeatRequest info;
        readonly object gate = new object();
        readonly SemaphoreSlim wake = new SemaphoreSlim(0, 1);

        HakutakuServerQueryResponder? responder;
        CancellationTokenSource? stop;
        Task? loop;
        SynchronizationContext? context;
        string? listingToken;
        bool listed;

        // The info is copied, so changing the object afterwards does nothing: use SetPlayers or UpdateInfo.
        public HakutakuServerListing(HakutakuServerInstanceAPI api, ServerHeartbeatRequest info)
        {
            this.api = api;
            this.info = Copy(info);
        }

        // The listing's id once a heartbeat got through, otherwise empty.
        public string ListingId { get; private set; } = "";

        // The responder answering on the query port, once started.
        public HakutakuServerQueryResponder? Responder => responder;

        // Binds the query port (throws SocketException if it's taken) and starts the heartbeats.
        public void Start()
        {
            lock (gate)
            {
                if (stop != null) return;
                context = SynchronizationContext.Current;
                responder = new HakutakuServerQueryResponder(info.QueryPort)
                {
                    Players = info.Players,
                    MaxPlayers = info.MaxPlayers,
                    HasPassword = info.HasPassword,
                };
                stop = new CancellationTokenSource();
                var token = stop.Token;
                loop = Task.Run(() => RunAsync(token));
            }
        }

        // The usual change: answered by the next ping at once, and sent to Hakutaku within a few seconds.
        public void SetPlayers(int players) => UpdateInfo(i => i.Players = players);

        // Any other change (map, name, password...). GamePort, QueryPort and Community can't change once
        // started; changes to them are ignored.
        public void UpdateInfo(Action<ServerHeartbeatRequest> change)
        {
            lock (gate)
            {
                int gamePort = info.GamePort, queryPort = info.QueryPort;
                var community = info.Community;
                change(info);
                info.GamePort = gamePort;
                info.QueryPort = queryPort;
                info.Community = community;
                if (responder != null)
                {
                    responder.Players = info.Players;
                    responder.MaxPlayers = info.MaxPlayers;
                    responder.HasPassword = info.HasPassword;
                }
            }
            try
            {
                wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // an update is already waiting to go
            }
        }

        // Who the player joining with this join ticket is, for this listing (and, on an official server, also a
        // ticket asked for with AnyOfficialServer). NotListed until the first heartbeat has got through. See
        // HakutakuServerInstanceAPI.RedeemJoinTicketAsync for what to do with each error; never retry one.
        public Task<HakutakuServerResult<RedeemJoinTicketResult>> RedeemJoinTicketAsync(string joinTicket)
        {
            RedeemJoinTicketRequest request;
            lock (gate)
            {
                if (!listed)
                    return Task.FromResult(HakutakuServerInstanceAPI.Fail<RedeemJoinTicketResult>(
                        info.Community ? Routes.RedeemKeyless : Routes.RedeemKeyed, HakutakuServerErrorCode.NotListed,
                        "this server isn't listed yet: wait for the first Heartbeat event"));
                request = new RedeemJoinTicketRequest
                {
                    JoinTicket = joinTicket,
                    GamePort = info.GamePort,
                    Community = info.Community,
                    ListingToken = listingToken,
                };
            }
            return api.RedeemJoinTicketAsync(request);
        }

        // The callback version, raised on the caller's SynchronizationContext.
        public async void RedeemJoinTicket(string joinTicket, Action<RedeemJoinTicketResult>? resultCallback, Action<HakutakuServerError>? errorCallback)
        {
            var result = await RedeemJoinTicketAsync(joinTicket);
            if (result.Error != null) errorCallback?.Invoke(result.Error);
            else resultCallback?.Invoke(result.Result!);
        }

        // Stops the heartbeats and the responder, and takes the listing down (waiting at most the API's timeout).
        public async Task StopAsync()
        {
            CancellationTokenSource? cancel;
            Task? running;
            lock (gate)
            {
                cancel = stop;
                running = loop;
                stop = null;
                loop = null;
            }
            if (cancel == null) return;

            cancel.Cancel();
            try
            {
                if (running != null) await running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            cancel.Dispose();

            responder?.Dispose();
            responder = null;

            if (!listed) return;
            listed = false;
            var removed = await api.RemoveServerListingAsync(new RemoveServerListingRequest
            {
                GamePort = info.GamePort,
                Community = info.Community,
                ListingToken = listingToken,
            }).ConfigureAwait(false);
            if (removed.Error != null && removed.Error.Error != HakutakuServerErrorCode.NotFound) Raise(Error, removed.Error);
        }

        // For OnApplicationQuit and the like, where nothing can be awaited: stops, waiting at most two seconds
        // for the listing to come down. If it doesn't make it, the listing expires by itself in 90 seconds.
        public void Dispose()
        {
            try
            {
                StopAsync().Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
            }
        }

        async Task RunAsync(CancellationToken cancel)
        {
            var interval = DefaultInterval;
            var lastSent = DateTime.MinValue;
            while (!cancel.IsCancellationRequested)
            {
                var wait = MinUpdateGap - (DateTime.UtcNow - lastSent);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel).ConfigureAwait(false);

                ServerHeartbeatRequest snapshot;
                lock (gate)
                {
                    snapshot = Copy(info);
                    snapshot.ListingToken = listingToken;
                }

                lastSent = DateTime.UtcNow;
                var reply = await api.SendServerHeartbeatAsync(snapshot).ConfigureAwait(false);
                if (cancel.IsCancellationRequested) return;

                if (reply.Error != null)
                {
                    Raise(Error, reply.Error);
                }
                else
                {
                    var result = reply.Result!;
                    lock (gate)
                    {
                        if (!string.IsNullOrEmpty(result.ListingToken)) listingToken = result.ListingToken;
                        ListingId = result.ListingId;
                        listed = true;
                    }
                    if (result.HeartbeatSeconds > 0) interval = TimeSpan.FromSeconds(Math.Max(result.HeartbeatSeconds, MinUpdateGap.TotalSeconds));
                    Raise(Heartbeat, result);
                    if (!result.QueryReachable)
                    {
                        Raise(Error, new HakutakuServerError
                        {
                            ApiEndpoint = Routes.HeartbeatKeyless,
                            Error = HakutakuServerErrorCode.QueryPortUnreachable,
                            ErrorMessage = "still listed, but Hakutaku couldn't reach the query port this time; the listing is hidden if that lasts 25 minutes",
                        });
                    }
                }

                // the next heartbeat, or sooner if the info changed
                await wake.WaitAsync(interval, cancel).ConfigureAwait(false);
            }
        }

        void Raise<T>(Action<T>? handler, T value)
        {
            if (handler == null) return;
            var target = context;
            if (target != null) target.Post(_ => handler(value), null);
            else handler(value);
        }

        static ServerHeartbeatRequest Copy(ServerHeartbeatRequest i) =>
            new ServerHeartbeatRequest
            {
                GamePort = i.GamePort,
                QueryPort = i.QueryPort,
                Name = i.Name,
                Map = i.Map,
                Mode = i.Mode,
                Version = i.Version,
                Players = i.Players,
                MaxPlayers = i.MaxPlayers,
                HasPassword = i.HasPassword,
                Tags = i.Tags == null ? null : new List<string>(i.Tags),
                Community = i.Community,
                ListingToken = i.ListingToken,
            };
    }
}
