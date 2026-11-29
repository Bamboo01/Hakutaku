# TODO

Roughly in dependency order, across three workstreams: the backend build
(1-3), production/CI-CD (4-6), and the C++ ingestion plane (7). See
[CLAUDE.md](CLAUDE.md) for the overall project context.

---

## 1. Expand the domain model

**Done.** `Player`, `Character` and `TelemetryEvent` exist in
`server/Models/Players/` with a migration and `GET`/`POST` endpoints for each.

- [x] `User` / title-account entity — decided not needed: this backend serves a
      single game, so User and Player are 1:1 and `Player` is the account
- [x] `Character` entity, owned by a `Player`
- [x] A telemetry event entity + ingestion endpoint (`POST /api/events`) — this
      is also the contract the C++ ingestion plane (item 7) will eventually
      call into. Telemetry is player-scoped, not character-scoped.
- [x] EF Core migrations for each
- [x] CRUD/query endpoints for each, following the pattern already in
      `server/Program.cs`
- [x] Player data: the `player_data` table (player, tier, key, value), and
      `GET`/`POST /api/server/players/{id}/data` behind the server key, with
      limits on keys, values and changes per request. XP moved out of
      `Players.Xp` into a ReadOnly `Xp` key in one migration, and is gone from
      the player model, the login responses, the SDK and the simulator.
- [ ] **Run the XP migration on a copy of the production database before
      merging.** It is tested on made-up data, but merging deploys and the
      migration runs at startup, so check that every non-zero XP became a
      ReadOnly `Xp` key on real data first.

---

## 2. Auth / first-run admin

**Done for admins.** Argon2id password hashing, cookie sessions with idle and
absolute expiry, and owner-gated admin management all live in
`server/Auth/`, with the routes in `server/Endpoints/Admin/`. `HAKUTAKU_ADMIN_PASSWORD` is read by `OwnerSeeder` on the
first start against an empty database.

- [x] Admin entity — `admin_users` and `admin_sessions` (no separate `User`
      entity; see item 1, `Player` is the account)
- [x] Password hashing (Argon2id at OWASP minimums), login/logout endpoints,
      opaque session tokens stored only as SHA-256
- [x] `/api/players`, `/api/characters` and `/api/events` guarded with
      `.RequireAdmin()`; `/api/admin/admins` restricted to the owner
- [x] Player auth (`server/Endpoints/PlayerAuth/`): `player_identities` (device /
      email, steam reserved) and `player_sessions` tables. `POST
      /api/players/register` makes a guest and returns a server-minted device
      token once (stored only as SHA-256; the request's `hardwareId` is just
      recorded), `POST /api/players/login/device` signs in with it and never
      creates, `POST /api/players/link/email` adds email + password, and `POST
      /api/players/login/email` signs in by email. Verifying the email deletes
      the device token. Public routes are rate-limited and have their own Caddy
      `handle` blocks.
- [x] Optional, non-unique display names (`POST /api/players/display-name`)
- [x] Server keys for game servers: the `server_keys` table, owner-only
      `POST`/`GET`/`DELETE /api/admin/server-keys`, the `.RequireServerKey()`
      filter on the whole `/api/server` group, and the keys page in the admin UI.
      Caddy proxies `/api/server/*` publicly, so a homelab game server can reach it.
- [x] Session validate (`POST /api/server/sessions/validate`) and the server SDK
      (`sdk-server/`) with `AuthenticateSessionTicket`, `GetUserReadOnlyData` and
      `UpdateUserReadOnlyData`
- [ ] **Go live for the game server:** merge, make the production key on the
      keys page, put it in the homelab's environment as `HAKUTAKU_SERVER_KEY`,
      curl validate and an XP read and write from the homelab, run the probe
      against production with `--server-key` (and `--revoked-key`,
      `--expired-key`), then tell the lead it's live
- [ ] Refused server keys aren't rate-limited. Each costs one indexed lookup, so
      this is cheap, but a loose per-IP limit on failures would be tidy now that
      `/api/server/*` is public
- [ ] **Refresh tokens.** A verified player has no device token, so once the
      30-day session expires they must type their password again. A long-lived,
      rotating, revocable refresh token per install fixes that, and is also the
      place for a one-active-device policy
- [ ] Rate limits are per IP only. Mobile carriers put many players behind one
      IP (CGNAT), so at scale these need keying by device or account as well
- [ ] Platform sign-in (Sign in with Apple, Google, Steam) as more identity
      providers; Steam is already reserved in `PlayerProvider`
- [x] Email verification (6-digit code, 15 min, 5 guesses) and password reset by
      emailed code, via `IEmailSender` (`server/SEmail/`; SMTP through
      MailKit, or logged to the console when `SMTP_HOST` is unset)
- [ ] **Configure a real SMTP server before relying on it.** Until `SMTP_*` is
      set in `/var/lib/jenkins/hakutaku.env` on the VM, production only writes
      the codes to the app log, and nobody gets an email. It also needs a sender
      address that mail providers will accept, which a `nip.io` domain is not.
- [x] An unverified email only holds its address for 24 hours; after that the
      next link replaces it, so nobody can lock the real owner out
- [ ] `verify` and `resend` still give a taken-email caller away.
      Also: no way
      to change or unlink an email, and old sessions and codes are never deleted
- [ ] **A player token only unlocks the email routes.** `/api/characters` and
      `/api/events` are still admin-gated, and there is no player logout, no
      session cleanup and no `player_bans`. A game server reaches player data
      with a server key instead. This is what still blocks items 7 and 8.
- [ ] Decide whether to move to the TDD's `bigint`/`entities` keys; the player
      tables use `uuid` player ids to match `Players.Id`
- [ ] Rename the data endpoints to singular (`/api/players` -> `/api/player`)
      when they go public

---

## 3. MVP verification pass

- [x] Every endpoint from item 1 hit end to end with curl: player → character →
      event, read back, foreign keys and the server-side timestamp confirmed
- [ ] A saved Postman collection for the same flow, so it can be re-run
- [ ] Confirm `docker compose -f compose.dev.yaml up --build` still builds and
      serves the full stack. `compose.dev.yaml` now sets `HAKUTAKU_DOMAIN: ":80"`
      for Caddy because the Caddyfile is shared with `compose.yaml` — untested.

---

## 4. Production deploy: a real `compose.yaml` + TLS

**Done.** `compose.yaml` + the updated `Caddyfile` are deployed and verified on
the team43 VM (`51.79.242.169`), using `51.79.242.169.nip.io` as
`HAKUTAKU_DOMAIN` (a free wildcard-DNS service that resolves straight to the
IP, so no domain registration was needed). Caddy obtained a real Let's Encrypt
certificate on the first attempt and `/Health` and `/api/players` both respond
correctly over HTTPS through the full path (browser → Caddy → app → postgres).

**Watch out for next time:** the cert was requested from Let's Encrypt's
*production* CA directly (no staging test first). That's fine as a one-off,
but Let's Encrypt allows only 5 duplicate certificates per week for the same
domain — so avoid repeated `docker compose down -v` (which wipes the
`caddy_data` volume, forcing a fresh certificate request) in quick succession
against this same domain while testing.

Original notes below, kept for reference.

Today there is exactly one compose file, `compose.dev.yaml`, and it is
local-only: hardcoded credentials, no TLS, Postgres bound to your machine. A
production deploy needs a second file. **Do not deploy `compose.dev.yaml`.**

### What Caddy is actually doing

Caddy is a **reverse proxy**. It's the only thing listening on the public
internet. A browser talks to Caddy; Caddy forwards the request to the API
container on its internal port and passes the response back.

```
browser ──https:443──> caddy ──http:8080──> app ──5432──> postgres
         (public)              (docker network, not public)
```

Two reasons to bother: the API never gets exposed directly, and Caddy handles
HTTPS certificates for you so the app doesn't have to know TLS exists.

### Why there's no HTTPS yet

`Caddyfile` currently reads (Caddy accepts the brace on its own line, though it
warns — see item 6):

```
:80
{
	reverse_proxy app:8080
}
```

`:80` means "serve plain HTTP on port 80, for any hostname." Caddy will happily
get you a certificate automatically, but **only if you give it a real domain
name instead of a bare port.** It can't get a certificate for `localhost` or for
an IP address, because of how the issuing process works:

Caddy asks Let's Encrypt for a certificate for `backend.example.com`. Let's
Encrypt has to verify you actually control that name, so it makes an HTTP
request to `http://backend.example.com/.well-known/acme-challenge/<random>` and
checks that your server answers with the expected value. That round trip is why:

- the domain's **DNS A record must already point at the machine** before you
  start Caddy, and
- **port 80 must stay open** even though you want HTTPS. It's used for the
  challenge and for redirecting http → https.

### What needs to change

**`Caddyfile`** — swap the port for a domain:

```
{$HAKUTAKU_DOMAIN} {
	reverse_proxy app:8080
}
```

`{$HAKUTAKU_DOMAIN}` is *Caddy's* environment-variable syntax. Note the brace
and dollar are the other way round from Compose's `${HAKUTAKU_DOMAIN}` — easy to
mix up, and Caddy will treat a wrong one as a literal hostname.

There's no redirect directive to write: once the site address is a real domain,
Caddy turns on automatic HTTPS, which issues the certificate *and* installs the
http→https redirect on port 80 for you. That's the whole reason the snippet
looks too short to be doing this much.

**`compose.yaml`** (new file) — the caddy service needs three things it doesn't
have today:

```yaml
  caddy:
    image: caddy:2
    restart: unless-stopped
    ports:
      - "80:80"      # required for the ACME challenge + http→https redirect
      - "443:443"    # missing today
    environment:
      HAKUTAKU_DOMAIN: ${HAKUTAKU_DOMAIN}
    volumes:
      - ./Caddyfile:/etc/caddy/Caddyfile:ro
      - caddy_data:/data       # certificates + ACME account key
      - caddy_config:/config
    depends_on:
      - app

volumes:
  caddy_data:
  caddy_config:
```

**The `caddy_data` volume is the one people forget.** Caddy stores your issued
certificates *and* your Let's Encrypt account key in `/data`. Without a volume,
that's wiped every time the container is recreated, so Caddy re-requests
certificates from scratch on each deploy. Let's Encrypt allows **5 duplicate
certificates per week** — burn through that and your site has no valid
certificate until the window resets. Nothing warns you until it's too late.

### Test with staging first

While you're getting this working, point Caddy at Let's Encrypt's staging
environment, which has far looser rate limits. Add this as a global block at the
very top of the `Caddyfile`:

```
{
	acme_ca https://acme-staging-v02.api.letsencrypt.org/directory
}
```

Staging certificates are *not* trusted by browsers, so you'll get a warning page
— that's expected. It proves DNS, ports, and the challenge all work. Once the
warning is the only problem left, delete the block, run
`docker compose down && docker compose up -d`, and you'll get a real
certificate.

Watch it happen with `docker compose logs -f caddy`.

### Deploy checklist, once the above exists

- [x] Host with a public IP, ports 22/80/443 open, nothing else
- [x] DNS pointing at it — used `51.79.242.169.nip.io` instead of a registered
      domain, no A record to manage
- [x] Docker installed (`curl -fsSL https://get.docker.com | sh`)
- [x] 2 GB swap (pre-set on the team43 VM)
- [x] `.env` created with a real `POSTGRES_PASSWORD` and `HAKUTAKU_DOMAIN`
      (`openssl rand -base64 32` for secrets) — local-only, not committed
- [x] Postgres **not** port-mapped in `compose.yaml` — internal network only

---

## 5. Publish an image

**Decided: build on the server, no registry.** Jenkins checks the repo out on the
VM and runs `docker compose up -d --build` from its workspace (see item 6). The
build takes about a minute on the VM. Publishing to GHCR only becomes worth it if
the VM's 4 GB of RAM turns out to be too tight for building alongside Jenkins.

The readme's old `docker compose pull && docker compose up -d` update
instructions are still wrong, because no image is published anywhere.

---

## 6. CI/CD with Jenkins

**Mostly done.** Jenkins runs on the team43 VM, installed from the official apt
repo. Its web UI is not public: reach it with an SSH tunnel
(`ssh -L 8081:localhost:8080 team43@51.79.242.169`, then `http://localhost:8081`).
The `Jenkinsfile` in the repo root deploys `compose.yaml` and then smoke-tests
`/Health` over HTTPS. The job polls GitHub every ~2 minutes and watches `master`.

- [x] Stand up Jenkins on the VM
- [x] Pipeline stages: deploy → smoke test. There is no separate test stage:
      `server.Tests` exists now but Jenkins doesn't run it.
- [ ] Run `server.Tests` as a Jenkins stage before the deploy. The integration
      tests need a Postgres, so the stage needs one (a container, or the one
      the stack already uses).
- [x] Deploy mechanism decided (item 5): build on the server
- [x] Encode it in a `Jenkinsfile`
- [ ] Confirm a merge to `master` triggers a build by itself. Build #2 (on master)
      passed, but it was started by hand with Build Now.

Things that would trip up a rebuild of this setup: the `jenkins` user must be in
the `docker` group; the pipeline reads secrets from
`/var/lib/jenkins/hakutaku.env` (a copy of the VM's `.env`, owned by `jenkins`,
mode 600) because it can't read `/home/team43`; and `-p hakutaku` in the
`Jenkinsfile` must stay, or a second stack with a fresh empty database gets
created.

---

## 7. C++ telemetry ingestion plane (stretch)

**First version done.** `ingest/` (hakutaku-ingest, C++20) takes events from
game servers at `POST /ingest/events`, checks them, and batches them into the
app's new `POST /api/server/events/batch`. See `docs/components/ingestion.md`.

- [x] Decide the contract: it POSTs batches to the API, so the event rules stay
      in one place (`EventRules.cs`) and a schema change never needs C++ changes
- [x] Scope it as a separate service/binary: its own container, published by
      Caddy at `/ingest/events` only
- [ ] **Go live:** make an `ingest` server key, put it in the VM's `.env` and
      Jenkins' `hakutaku.env` as `INGEST_SERVER_KEY`, and point the game server
      at `/ingest/events`
- [ ] `WriteTelemetryEvents` in the server SDK, so the game server doesn't
      hand-write the call
- [ ] Events from game clients with a player token (only servers can send today)
- [ ] An idempotency key per event: delivery is at least once, so a lost answer
      followed by a retry can store a batch twice
- [ ] Run the C++ tests as their own Jenkins stage (today only inside the
      Docker build)

---

## 8. `sdk/` and `simulator/`

**Started.** `sdk/` is a PlayFab-style C# client library (netstandard2.1, C# 9,
so it can go into Unity as-is), and `simulator/` is a .NET console app that
makes mock players through it. `simulator probe` checks the player-auth flows
and that every admin-only route turns a player token away. See
`docs/components/sdk.md` and `docs/components/simulator.md`. The C++ ingestion
service that `simulator/` was once meant for is item 7.

- [x] Unity package (`unity/com.hakutaku.sdk/`) with both SDKs as DLLs, a
      settings asset and window, and the server SDK kept out of client builds;
      plus a demo project (`unity/HakutakuDemo/`). See `docs/components/unity.md`
- [ ] Open the demo in Unity and press Play. It's only been compiled against
      Unity's assemblies with `dotnet` so far, because batch mode had no licence
- [ ] When characters and events open to player tokens (item 2), update the
      SDK's wire mapping in `sdk/ServerContract.cs` and the probe's
      `AccessChecks` expectations in `simulator/Probe.cs`
- [ ] A `UnityWebRequest` version of `sdk/HakutakuHttp.cs` for WebGL builds
- [ ] Machine-readable error codes in the server's `{ error }` bodies, so the
      SDK doesn't have to infer everything from the HTTP status
- [ ] Run `simulator probe` from Jenkins after a deploy. It makes permanent
      players (no delete route exists), so it needs either a delete route or a
      separate database first

---

## 9. Smaller items

- [x] Server browser (`docs/components/server-browser.md`): official (server key) and
      community (keyless) listings over an HTTPS heartbeat, rate-limited per IP, a UDP
      ping (HKQ) checked by Hakutaku before listing and used by clients for latency, both
      SDKs, a Unity component and a demo section.
- [x] Join tickets (`docs/components/server-browser.md#joining-a-server`): a player hands a game
      server a single-use, two-minute ticket for that one server instead of their session token,
      so community servers can check logins and no server can act as the player.
- [ ] The game's authenticator: switch it from `AuthenticateSessionTicket` to join tickets for
      every server, then consider retiring `sessions/validate`.
- [ ] **Before relying on the server browser in production:** check the VM can send UDP
      out (Hakutaku pings each new listing's query port). If it can't, every heartbeat is a
      `422`; set `ServerBrowser__VerifyQueryPort=false` on the app until it can.
- [ ] Open the Unity demo and press Play with the server-browser section: it was only
      built as DLLs, not compiled against Unity's own assemblies.
- [x] An admin page for listings: Game servers → Server list (`GameServersPage.vue`, from
      `GET /api/admin/server-listings`), every listing with why a hidden one is hidden, the
      join tickets waiting, a card on the Overview and a Servers column on the keys page.
- [ ] Server browser follow-ups: letting a keyed server name its own address (for a VPN or
      split NAT), and moderation for community servers (a ban by address, since removing a
      listing only lasts until its next heartbeat).

- [ ] `server/appsettings.Development.json` has the dev password in source
      control. Fine for local-only credentials; move to user-secrets if it ever
      becomes a real one.
- [x] The stale "sample code" comment is gone: models are now one type per file under
      `server/Models/`, grouped into `Admin/` and `Players/`.
- [x] Caddyfile formatting warning — fixed when the Caddyfile was rewritten for
      `{$HAKUTAKU_DOMAIN}`; the VM's Caddy logs no longer show it.
