# Server browser

Game servers list themselves, players fetch the list from Hakutaku, then ping each
server directly. It mixes two well-known designs:

- **Like EOS or PlayFab**, every heartbeat a server sends carries everything it says
  about itself (name, map, mode, version, player counts, tags). Hakutaku stores that
  and hands it to players, so one call fills the list.
- **Like Valve's master server and A2S**, the client then pings each server's
  *query port* over UDP. The ping gives the real latency and a live player count,
  which can be up to 30 seconds fresher than the list's.

There are two kinds of listing, like Valve's GSLT and anonymous servers:

| | Official | Community |
|---|---|---|
| Heartbeat route | `POST /api/server/browser/heartbeat` | `POST /api/browser/heartbeat` |
| Needs | A [server key](auth.md) | Nothing (rate-limited per IP) |
| Owned by | Its key | Whoever holds its listing token |
| Per address | No cap | At most 10 live listings |
| In the list | First, `official: true` | After, `official: false` |
| Revoking | Revoking or expiring the key hides it at once | `ServerBrowser:AllowKeyless=false` hides every one |

## How a listing works

```mermaid
sequenceDiagram
    participant GS as Game server
    participant H as Hakutaku
    participant P as Player
    GS->>H: POST heartbeat (HTTPS, every 30 s)
    H->>GS: HKQ ping to observed IP : queryPort (UDP)
    GS-->>H: pong
    H-->>GS: 200 {id, address, listingToken?}
    P->>H: GET /api/browser/servers (player token)
    H-->>P: servers with their info
    P->>GS: HKQ ping (UDP)
    GS-->>P: pong: latency, live players
    P->>GS: connect to address : gamePort
```

- **The address is always the one Hakutaku saw the heartbeat come from**, never one
  the server sends. Caddy sets `X-Forwarded-For` itself and ignores what a client
  sends in it, so it can't be forged from outside. That means a caller can only list,
  or make Hakutaku ping, *its own* IP. The simulator's probe checks this against the
  public domain on every run, since it depends on Caddy's default behaviour
  (`trusted_proxies` unset).
- **The ports are claimed.** The query port is checked: Hakutaku pings it before a
  listing is shown, again when the server moves to a new query port, and again every
  10 minutes. The game port can't be checked, but it can only point at the caller's
  own IP, so a wrong one only breaks the caller's own listing.
- **A listing is its address and game port.** A heartbeat replaces everything the
  server said before, so sending the same one twice is harmless.
- **Timing:**

    | After | What happens |
    |---|---|
    | 90 s without a heartbeat | Hidden from the list. Nobody owns it any more, so anyone at that address can take it |
    | 10 min without a heartbeat | The row is deleted (by the next heartbeat from anyone; there's no background job) |
    | 10 min since the last good ping | Pinged again on the next heartbeat |
    | 25 min since the last good ping | Hidden. A failed recheck never deletes a listing; it only gets this long to recover |

- **Who may change or remove a live listing:** its key, for an official one. For a
  community one, whoever sends its listing token, which the first heartbeat returns
  once (only its SHA-256 is stored). A server key takes over a live community listing
  at its address and port, but never another key's. A keyless caller never takes
  over anything that's still live.
- Non-public addresses (loopback, private, CGNAT, link-local, multicast) are refused
  with `400 address_not_public`, unless `ServerBrowser:AllowPrivateAddresses` is on.
  It is on in `appsettings.Development.json` and `compose.dev.yaml`, and off in
  production.

## HKQ, the UDP ping

| Packet | Bytes |
|---|---|
| Ping (32 bytes) | `"HKQ1"` · `0x01` · 8-byte nonce · zeros |
| Pong (24 bytes) | `"HKQ1"` · `0x81` · the ping's nonce · players u16 LE · maxPlayers u16 LE · flags (bit 0: password) · zeros |

A pong is never bigger than the ping, so a query port can't be used to amplify an
attack on someone else. That's why HKQ needs no challenge round trip (Valve added
one to A2S for exactly that reason). Anything that isn't an exact ping is dropped.

There are two copies of the packet code: `sdk/HakutakuQueryProtocol.cs` (both SDKs)
and `server/Services/ServerQueryProbe.cs` (Hakutaku's probe). `ServerQueryTests` runs
each against the other over real loopback sockets, so they can't drift apart.

Hakutaku's probe sends from a connected socket, so only the address and port being
checked can answer it. It waits one second per try and tries twice. At most 32 probes
run at once, and a heartbeat that finds them all busy gets `503 probe_busy`. A probe
never runs while a database transaction is open.

## Game server side (server SDK)

```csharp
var server = HakutakuServerSettings.CreateApi();     // URL and key from the environment
var listing = new HakutakuServerListing(server, new ServerHeartbeatRequest
{
    GamePort = 7777, QueryPort = 7778,
    Name = "EU #1", Map = "Docks", Version = Application.version, MaxPlayers = 16,
    Community = false,   // true to list without a key
});
listing.Error += e => Debug.LogWarning(e.GenerateErrorReport());
listing.Start();          // binds the query port and starts the heartbeats
listing.SetPlayers(n);    // on every join and leave
listing.Dispose();        // on shutdown: takes the listing down (waits at most 2 s)
```

`HakutakuServerListing` runs a `HakutakuServerQueryResponder` on the query port. It
sends a heartbeat every 30 seconds, and a changed player count goes out within 5
seconds (never sooner, so the IP's rate limit holds). It keeps the listing token and
raises `Heartbeat` and `Error` on the thread that called `Start`. It never throws
after `Start`; a failed heartbeat is just tried again next time.

In Unity, add **Hakutaku → Server Listing** (`HakutakuServerListingBehaviour`) to the
game server's scene instead, and call `SetPlayers`. It only exists where the server
SDK does: the editor, a Dedicated Server build, or a build with `HAKUTAKU_SERVER`
defined. A game where a player hosts needs `HAKUTAKU_SERVER` in its client build, and
`Community` ticked. That doesn't put a server key in the build, because the key only
ever comes from the environment.

A missing key never quietly turns an official server into a community one. Without a
key, and without `Community`, every heartbeat fails with `MissingServerKey`.

| Error | Meaning |
|---|---|
| `QueryPortUnreachable` | 422: forward the query port (UDP) and check the responder is running. As an `Error` event after a `200`, the regular recheck failed: still listed, hidden after 25 minutes |
| `ListingOwned` | 409: another key, or a community listing whose token this server lacks. A restarted community server sees this until its old listing goes stale (90 s) |
| `KeylessListingDisabled` | 403: community listings are switched off |
| `AddressNotPublic` | 400: the heartbeat came from a loopback or LAN address |
| `TooManyRequests` | 429: the rate limit (60 a minute per IP), or 10 community listings already at this address |

## Player side (client SDK)

```csharp
HakutakuClientAPI.GetServerList(new GetServerListRequest { Version = Application.version },
    async list =>
    {
        var pings = (await HakutakuClientAPI.PingServersAsync(new PingServersRequest { Servers = list.Servers })).Result.Pings;
        foreach (var s in list.Servers)
            Show(s, pings.TryGetValue(s.ListingId, out var p) ? p : null);   // no ping: unreachable from here
    },
    error => Debug.LogError(error.GenerateErrorReport()));
```

The list needs a player session and returns up to 500 servers: official first, then
the fullest. Filter by `version` and `official` on the server, and by anything else
yourself. `PingServers` pings 32 at a time and leaves out any server that didn't
answer within a second. WebGL has no UDP sockets, so there every ping fails with
`ConnectionError`, and the list still works without pings.

A community server's name and tags are whatever its owner typed, so treat them as
untrusted text.

## Joining a server

A player never gives a game server their session ticket. That ticket signs every call as the
player for 30 days, so a server that had it could act as them: rename them, or link its own
email and password to a guest account and take it over. Instead, just before connecting, the
client gets a **join ticket** for that one server, and the server trades it for who the player
is.

```mermaid
sequenceDiagram
    participant P as Player
    participant H as Hakutaku
    participant GS as Game server
    P->>H: POST /api/browser/join {listingId} (session token)
    H-->>P: {joinTicket: "hkj_...", expiresAt}
    P->>GS: connect, sending the join ticket
    GS->>H: POST .../join/redeem {joinTicket, gamePort} (key, or listing token)
    H-->>GS: {playerId, displayName}
    GS-->>P: accepted
```

A join ticket:

- **works once.** Redeeming deletes it, and of two servers redeeming one ticket at once only
  one gets the player.
- **lasts two minutes.** Get it right before connecting, not when the list is fetched.
- **only works on the server it was asked for.** That is its listing's owner: its key, or, for
  a community listing, whoever has its listing token. A listing that changes owner (a key taking
  over a community one, or a stale one being re-listed) loses its tickets.
- **dies with the session.** A password reset or an expired session makes it worthless.

So a server that gets a ticket learns who the player is and nothing more. It can't act as them
on Hakutaku, and it can't use the ticket on another server.

### Which ticket

| The player is joining | They ask for | Who can redeem it |
|---|---|---|
| A server from the list | `ListingId` (changes when the server restarts), or its `Address` and `GamePort` (don't, so they suit favourites and invites) | That listing's owner |
| An official server that isn't in the list (direct connect, matchmaking) | `AnyOfficialServer = true` | Any server with an active server key. Official servers are yours, and can already read any player's data |

Only ask for a ticket for a server you picked from the list or got from your own matchmaker,
never for a listing id or address the server you're joining sent you.

### Client side

```csharp
// as the player picks a server and the game is about to connect
HakutakuClientAPI.GetJoinTicket(new GetJoinTicketRequest { ListingId = server.ListingId },
    ticket => Connect(server.Address, server.GamePort, ticket.JoinTicket),
    error =>
    {
        if (error.Error == HakutakuErrorCode.ServerNotJoinable) RefreshList();   // it restarted or went away
        else Debug.LogError(error.GenerateErrorReport());
    });
```

Get a new ticket for every connection attempt, reconnects included.

### Server side

`HakutakuServerListing.RedeemJoinTicketAsync(ticket)` fills in the game port and listing token
itself. Hold the connection while it runs (NGO's connection approval with `Pending`, or a
Mirror authenticator), then:

```csharp
var who = await listing.RedeemJoinTicketAsync(joinTicket);
if (who.Error == null) Accept(who.Result.PlayerId);
else if (who.Error.Error == HakutakuServerErrorCode.InvalidSessionTicket) Reject();   // a bad ticket
else if (who.Error.IsHakutakuUnavailable) AcceptOfflineOrReject();                    // the game's call
else Reject();   // NotListed, ListingOwned, TooManyRequests: this server's problem, so log it
```

| Error | Meaning |
|---|---|
| `InvalidSessionTicket` | `401 invalid_ticket`: unknown, expired, already used, for another server, or its session was revoked. All of these get the same answer, so a player learns nothing by trying tickets |
| `NotListed` | `404`: this server has no listing of its own at its address and game port (never listed, expired, removed), or the listing hasn't had its first heartbeat yet |
| `ListingOwned` | `409`: the listing at that address and port belongs to someone else now |
| `TooManyRequests` | `429`: a community server's rate limit (300 a minute per IP). Not a bad ticket: the player gets a new one and tries again |

The server's own listing is checked **before** the ticket, and those refusals don't use the
ticket up. So a server whose listing went away says so, instead of turning every player away
as a cheat.

**Never retry a redeem.** If the answer is lost, the ticket may already be used, and a retry
would read as a bad ticket. The player connects again with a new one. The SDK never retries.

An official server that isn't listed uses `HakutakuServerInstanceAPI.RedeemJoinTicketAsync`
with `GamePort = 0`, and then only redeems `AnyOfficialServer` tickets.

`AuthenticateSessionTicket` (`sessions/validate`) still works, for a game that hasn't switched
yet. It means sending the server the session ticket itself, so use it only with your own
servers, over an encrypted connection.

### Limits

| | |
|---|---|
| Getting a ticket | 300 a minute per IP, then 30 a minute per player. Asking again for the same server replaces the earlier ticket |
| Community redeem | 300 a minute per IP |
| Keyed redeem | No per-IP limit, like `sessions/validate`: the key is the gate, and a bucket shared with the public route would let junk sent there starve an official server |

## Configuration

| Setting | Default | |
|---|---|---|
| `ServerBrowser:VerifyQueryPort` | `true` | Ping the query port before listing. Turn it off only if the VM can't send UDP out |
| `ServerBrowser:AllowPrivateAddresses` | `false` | List loopback and LAN addresses. On in Development |
| `ServerBrowser:AllowKeyless` | `true` | The kill switch for community listings: off, keyless heartbeats get `403` and existing ones are hidden |

As environment variables these are `ServerBrowser__VerifyQueryPort` and so on.

## Running it locally

Run the API with `dotnet watch` (Development), then run `cd simulator && dotnet run -- probe`.
Its *Server browser* step lists a mock server without a key, finds it in the list,
pings it, joins it with a join ticket (once, then again with the same ticket, which is
refused) and removes it. Through Docker (`compose.dev.yaml`) the app sees every
request come from the bridge gateway (`172.x`), which players on the same machine
can't reach, so the local round trip is a `dotnet watch` thing.

## Known limits

- A server whose HTTPS traffic leaves from a different IP than its game traffic (a
  VPN, split NAT) is listed at the wrong address. A later version could let keyed
  servers name their own address.
- `51.79.242.169.nip.io` only resolves over IPv4, so listings are IPv4 in practice.
- Nothing stops a server from reporting a fake name or player count. The ping shows
  the live count, and only an official server's key can be revoked.
- `ProxySetup.cs` trusts `X-Forwarded-For` from anything that reaches the app
  directly: the SSH tunnel, or another container on the compose network. Through
  those, an address can be forged. They are internal only, but it's the reason the
  public route's safety rests on Caddy.
- The admin UI's Server list page shows every listing and why a hidden one is hidden,
  but can't remove or ban one: a removed listing would be back on its next heartbeat.
  An official server is taken down by revoking its key; a community one can't be yet.
- A join ticket crosses the game's own network traffic. If that isn't encrypted, someone on the
  path can read it and use it first, but only to join that one server as that player, once,
  within two minutes. That's the whole of what a stolen ticket is worth.
- A community redeem checks the caller's address as well as its listing token, like `remove`. A
  server whose HTTPS traffic leaves from a different IP than its first heartbeat (see the first
  point) can't redeem.
