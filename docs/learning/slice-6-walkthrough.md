# Slice 6 Code Walkthrough — zero-cost Azure demo, self-hosted LXC, and two ways to ship one codebase

This is a guided read of Slice 6: the slice that answered *can one codebase run as a public
portfolio demo on permanent free Azure tiers and as the real product at home in a Proxmox LXC, at
$0/month in both places, without becoming two applications?* It also answered a question the
public URL forced into the open: *what stops a stranger from vandalising a room?* Slice 6 is two
deliverables — **6a** (the Azure demo) and **6b** (the self-hosted install) — but it is one story:
the mode is chosen by configuration at startup and by scripts at the edge, never by a fork of the
domain code.

It is written for the repo owner as a junior-developer tour: every term is defined where it first
matters, the code claims are tied to real files, and the last sections collect the questions that
are easy to ask twice.

**Read this beside the preserved snapshots of earlier work:**

- [`slice-1-walkthrough.md`](slice-1-walkthrough.md) — MIDI, `lyrics.json`, FFmpeg, and the
  importer. Slice 6 inherits its `InvariantGlobalization` decision and then has to make an
  exception for SQL Server.
- [`slice-2-walkthrough.md`](slice-2-walkthrough.md) — media endpoints, Web Audio, and the Canvas
  renderer. The cloud profile switches those media endpoints *off* and moves the bytes to static
  assets.
- [`slice-3-walkthrough.md`](slice-3-walkthrough.md) — rooms, the queue engine, EF Core
  persistence, and the phone remote. Its review left M2 (stage trust) and M3 (room leaks) open;
  Slice 6a closes them. Its QR section also carries a dated note about the `dev:lan` fix.
- [`slice-4-walkthrough.md`](slice-4-walkthrough.md) — the single-writer `PlaybackAuthority`,
  count-in, watchdog, clock sync, and cold-start rehydration. Slice 6's GC and claim reuse the
  same room `CommandLock`.
- [`slice-5-walkthrough.md`](slice-5-walkthrough.md) — zero-key `yt-dlp` search and downloads. The
  cloud profile disables that whole pipeline; self-host turns it on.
- [`../PROJECT_STATE.md`](../PROJECT_STATE.md) — the living snapshot. If this walkthrough and that
  snapshot disagree, the snapshot plus the code win, and one of them should be fixed.
- [`../adr/009-self-hosted-lxc-behind-reverse-proxy.md`](../adr/009-self-hosted-lxc-behind-reverse-proxy.md)
  — the self-hosted topology: one unprivileged LXC, bare-metal systemd, NPM-owned TLS.
- [`../adr/011-stage-claim-and-room-lifecycle.md`](../adr/011-stage-claim-and-room-lifecycle.md)
  — one live stage per room, the denial contract, idle-room GC, and code reuse.
- [`../adr/012-slice-6a-cloud-persistence-and-deployment.md`](../adr/012-slice-6a-cloud-persistence-and-deployment.md)
  — the provider switch, retry budget, zero-egress media, and the Azure shape.
- [`../adr/013-sqlclient-invariant-globalization-override.md`](../adr/013-sqlclient-invariant-globalization-override.md)
  — why two project files now say `InvariantGlobalization=false` while everything else says `true`.
- [`../review/slice-6a-review.md`](../review/slice-6a-review.md) — the cloud review, its two audit
  rounds, and the still-open backlog.
- [`../review/slice-6b-review.md`](../review/slice-6b-review.md) — the self-host review, the
  operator-path audit, and the re-audit addendum.
- [`../self-hosting.md`](../self-hosting.md) — the operator guide this slice produced: LXC,
  provisioner, NPM, firewall, backups, troubleshooting, and the manual acceptance checklist.

Test counts are quoted from [`../PROJECT_STATE.md`](../PROJECT_STATE.md) and the two reviews rather
than re-counted here: the final tree reports `dotnet build` **0 warnings / 0 errors**, and
`dotnet test` **371 passed / 48 skipped** locally (242 unit, 13 architecture, 116 integration). The
48 skips are the Docker-gated SQL Server, provider-matrix, cloud, and Aspire lanes; CI runs them,
and with Docker available the total is **419 passing** (371 plus the 48 container-gated lanes).
Vitest is **191 passed / 21 files**,
Playwright **16/16**, `shellcheck` plus `bash -n` clean, and `systemd-analyze verify` clean against
a `/bin/true` copy of the unit. One thing is deliberately *not* a repo test: the clean-host LXC
creation, NPM/Let's Encrypt/websocket setup, and the cellular-phone join-sing run are a **manual
operator checklist**, documented in [`../self-hosting.md` §11](../self-hosting.md#11-acceptance-checklist).

---

## 1. What Slice 6 set out to solve

### 1.1 The problem: one product, two radically different homes

By the end of Slice 5 the project could do the whole party loop locally: import or download a song,
queue it from a phone, and have a browser stage play it with synchronized lyrics. Everything ran on
one developer machine behind a Vite proxy, with PostgreSQL on loopback and no reverse proxy.

Two audiences were still unserved:

1. **The recruiter.** Someone evaluating the project wants to click one public URL and see it work.
   They will not clone a repo, install .NET, start Docker, and wait. The demo must therefore run on
   free hosting, survive idle periods, and never present a bill.
2. **The operator.** The repo owner wants the *real* thing at home: the full media library, YouTube
   ingestion, phones that work from cellular, TLS, and a $0 bill. That means an existing Proxmox
   host, an existing Nginx Proxy Manager, and one small container.

Those are not the same deployment. The public demo wants SQL Server because Azure SQL's free offer
is the only $0 managed database there, and it must not serve media bytes through a scale-to-zero
container. The home install wants PostgreSQL on loopback, full ingestion, and one same-origin
upstream. If the answer were "fork the API", the project would have two brains to keep in sync.

Slice 6's answer is **configuration, not forking**: one `Karaokay.Api.dll`, one domain model, one
hub, one queue engine — and a startup path that reads the environment, picks a database provider and
a media strategy, and refuses to boot in a half-configured state.

The commits line up cleanly with the two halves, which is a relief after Slice 4's ordering detour:
`dabcb3d` and `eb03166` are the Slice 6b spec, `345f1f2` is 6a, `64d7b11` is 6b, and `0c66abf` is the
shared re-audit. The follow-ups carry their own lessons: `a9248bc` is the invariant-globalization
fix (ADR-013), `e5535e4` makes the provider-matrix index tests delete the rows they create, and the
AppHost password history is `d9fb665` (wait for the database), `9946d83` (pin a literal so the
persisted volume survives restarts), `7a7bb45` (record M6 in the backlog), and finally 6b's generated
secret, which closes M6.

### 1.2 The same codebase in two shapes

```text
   A. PUBLIC DEMO — $0/month                       B. HOME INSTALL — $0/month
   ┌──────────────────────────────────────┐        ┌──────────────────────────────────────┐
   │ Azure Static Web Apps (Free)         │        │ phone / laptop (LAN or cellular)     │
   │  SPA bundle + /demo-tracks/*.opus    │        │   │ https://karaokay.<duckdns>       │
   │  staticwebapp.config.json            │        │   ▼                                  │
   └───────────────┬──────────────────────┘        │ Nginx Proxy Manager LXC              │
                   │ VITE_API_BASE_URL             │   ├── TLS (Let's Encrypt / DuckDNS)  │
                   ▼ (cross-origin REST+SignalR)   │   ├── Websockets Support ON          │
   ┌──────────────────────────────────────┐        │   └── proxy → http://<lxc>:5255      │
   │ Azure Container App (Consumption)    │        └───────────────┬──────────────────────┘
   │  minReplicas 0 · maxReplicas 1       │                        │ plain HTTP, private bridge
   │  sticky sessions · Single revision   │                        ▼
   │  ASPNETCORE_ENVIRONMENT=cloud        │        ┌──────────────────────────────────────┐
   │  Database__Provider=sqlserver        │        │ karaokay LXC (unprivileged Debian)   │
   │  Features__EnableMediaEndpoints=false│        │ karaokay-api.service (systemd)       │
   └───────────────┬──────────────────────┘        │   ├── /            SPA from wwwroot  │
                   │ EF Core + 61 s retry budget   │   ├── /api/*       Minimal API       │
                   ▼                               │   └── /hubs/stage  SignalR           │
   ┌──────────────────────────────────────┐        │ PostgreSQL 15+ → 127.0.0.1:5432 only │
   │ Azure SQL (GP_S_Gen5_2, free offer)  │        │ /etc/karaokay/karaokay.env (0640)    │
   │  auto-pause 15 min → 30–60 s wake    │        │ yt-dlp venv + FFmpeg + Deno 2.3+     │
   └──────────────────────────────────────┘        └──────────────────────────────────────┘
```

Read the diagram left-to-right as "same program, different wiring". The container on both sides is
the same publish output. What changes is:

- **which database driver loads** — `Database:Provider=sqlserver` versus unset/`postgres`;
- **who serves the SPA** — Static Web Apps (separate origin) versus Kestrel's own `wwwroot`
  (same origin);
- **whether media bytes exist as API routes** — off in cloud, on at home;
- **who terminates TLS and who is trusted to say what the public scheme/host is** — ACA ingress
  with a hosting switch versus an explicit NPM IP allow-list;
- **whether a reverse proxy is in front at all** — and therefore whether the SPA needs
  `VITE_API_BASE_URL` and CORS.

Everything else — `RoomRegistry`, `PlaybackAuthority`, the hub contract, the queue, the demo songs —
is identical. That is the point of the slice.

### 1.3 The constraints that shaped the design

| Constraint | What it forbids | How Slice 6 answers it |
|---|---|---|
| **C1 — $0/month, permanently** | Paid tiers, trials, managed Redis | Static Web Apps Free, Container Apps Consumption at `minReplicas: 0`, Azure SQL free offer with `AutoPause`, Log Analytics hard-capped; home path reuses owned hardware and free DNS/TLS |
| **C3 — two deployment modes, one codebase** | A cloud branch of the domain | One API; `Database:Provider`, `ASPNETCORE_ENVIRONMENT`, and feature flags select the mode |
| **Single-replica SignalR correctness** (ADR-001) | A distributed backplane or >1 replica | `maxReplicas: 1`; sticky sessions; self-host runs exactly one systemd unit |
| **No accounts, no cookies** | Server-side sessions or admin resets | The room code plus a SignalR connection id are the only identity; the stage claim is keyed on the connection and freed on disconnect |
| **A finite code space** | Letting every visit consume a code forever | `RoomGarbageCollector` closes idle rooms and a **filtered unique index** makes the code reusable |
| **Public, unauthenticated writes** | Trusting `JoinRequest.Role` or unlimited room creation | One stage claim per room, total denial for the second stage, per-IP room-create limit |
| **Cold start is normal, not an error** | A recruiter seeing a timeout | Branded "waking the stage…" / "Waking database…" copy, a 310 s startup probe, and a 61 s retry window |
| **Media must not cross the scale-to-zero API** | Serving `.opus` through Azure on every song | `EnableMediaEndpoints=false` in cloud; the stage resolves demo GUIDs to `/demo-tracks/…` static assets |
| **The operator's TLS/proxy already exists** | Kestrel owning 443 or a certificate | NPM terminates TLS; Kestrel speaks plain HTTP on 5255 and trusts forwarded headers only from the NPM IP |
| **The dev machine has no Docker** | Relying on local SQL Server tests | Docker-gated tests compile and skip locally; CI is the authority (ADR-012, §8.1) |

### 1.4 What Slice 6 deliberately does not do

- **It does not deploy itself.** Slice 6a is *deploy-ready, not deployed*. The repo owns bicep, the
  Dockerfile, and the workflows; the operator supplies `AZURE_CREDENTIALS`, `SQL_ADMIN_LOGIN`, and
  `SQL_ADMIN_PASSWORD`, runs `deploy-demo.yml` by hand, then sets `LIVE_DEMO_URL`. No live URL is
  committed — the README carries a marked placeholder.
- **It does not prove a clean host.** LXC creation, NPM configuration, Let's Encrypt issuance, and
  the cellular-phone run are the operator's checklist, not repo tests. The repo proves the
  *installation path* is reviewed and tested; it cannot prove your Proxmox box.
- **It does not ship a Docker Compose stack.** The self-host path is bare-metal systemd. Compose
  remains a documented secondary option and is **UNBUILT** ([`../self-hosting.md` §13](../self-hosting.md#13-alternative-docker-compose)).
- **It does not build Android.** The native Oboe stage and SkiaSharp renderer are Slice 7/8.
- **It does not add authentication.** The stage claim prevents a *second* stage, not a hostile
  first one; there is still no account system, and a room is disposable.
- **It does not add high availability.** One LXC and one replica are single points of failure by
  design; the answer is backups, not a backplane.
- **It does not add a retention job.** Closed rooms keep their rows as history; the filtered index
  only keeps their codes out of the pool.
- **It does not add rollback.** `deploy-selfhost.sh` leaves the new build in place and relies on
  `Restart=always`; a failed health check dumps the journal, it does not restore the previous
  publish directory (N-f).
- **It does not validate bicep locally.** `az bicep build` was unavailable on the slice machine; the
  first `deploy-demo.yml` run is the template's first compile.

---

## 2. New concepts, defined once

Slice 6 is deployment-heavy, so most of its new vocabulary is infrastructure rather than C#. Each
term below is used later without re-explanation.

### 2.1 **LXC** and the unprivileged container

**LXC** ("Linux Containers") is an operating-system-level virtualisation technology: a container
shares the host kernel but has its own filesystem, process tree, network namespace, and users. It
is lighter than a virtual machine because there is no second kernel.

An **unprivileged** LXC maps the container's `root` (uid 0) to an unprivileged uid on the host
(typically 100000+). Inside the container you are root; on the Proxmox host that process cannot
touch host files or devices it was not explicitly given. It is the default safe shape for a
home-lab service and the one `pct create --unprivileged 1` selects.

Why not Docker inside the LXC? Because the operator wanted a small, debuggable box where
`systemctl status karaokay-api` and `journalctl -u karaokay-api` are the whole troubleshooting
story, with no daemon-in-container layering. ADR-009 keeps Compose as a secondary path for people
who prefer it.

### 2.2 **Proxmox VE**, `pct`, and `pveam`

**Proxmox VE** is a Debian-based virtualisation host that manages both VMs and LXCs from one web UI
and CLI. `pveam` is the template manager (`pveam available`, `pveam download`), and `pct` is the
container toolkit (`pct create`, `pct start`, `pct push`, `pct exec`). `create-karaokay-lxc.sh` is a
*host-side* script: it must run as root on the Proxmox machine, not inside the container, so it
cannot be tested on a laptop. `shellcheck`/`bash -n` cover its syntax; the manual checklist covers
its behaviour.

### 2.3 **Reverse proxy** and **TLS termination**

A **reverse proxy** is a server that accepts a client connection and forwards it to an internal
service. Here, **Nginx Proxy Manager (NPM)** accepts `https://karaokay.delvserv.duckdns.org` and
forwards plain HTTP to `http://<karaokay-lxc-ip>:5255`.

**TLS termination** means the proxy, not the application, owns the certificate and decrypts
traffic; the hop from NPM to Kestrel is plain HTTP on a private bridge. Consequences:

- Kestrel never needs a certificate, port 443, or a certbot timer.
- Kestrel sees `http`, a private `Host`, and the proxy's IP — not what the browser typed. That is
  exactly why forwarded headers exist (§2.4).
- The application must not add `UseHttpsRedirection` or HSTS, because it is not the TLS endpoint.
  Redirecting to HTTPS from inside would loop or lie.

**DuckDNS** is a free dynamic-DNS service; the operator's `*.delvserv.duckdns.org` record points at
the home IP, and NPM obtains Let's Encrypt certificates for the subdomain.

### 2.4 **Forwarded headers** and **trusted proxies**

When a proxy forwards a request, the browser's original scheme, host, and IP are not in the
connection anymore. Proxies conventionally add:

- `X-Forwarded-For` — a comma-separated chain of client IPs, oldest (client) to newest (last proxy);
- `X-Forwarded-Proto` — `https` when the client used TLS at the proxy;
- `X-Forwarded-Host` — the host the client requested.

ASP.NET Core's `UseForwardedHeaders` middleware rewrites `HttpContext.Request.Scheme`,
`Request.Host`, and `Connection.RemoteIpAddress` from those headers — but only for requests that
came from a **trusted proxy**. Otherwise any client could send `X-Forwarded-Host: evil.example` and
poison the QR join URL or the rate-limit bucket.

Slice 6 uses two different trust models, and this is the single most confusing part of the slice:

| | Self-host (6b) | Cloud (6a) |
|---|---|---|
| Who trusts whom | App middleware trusts an explicit list: `ForwardedHeaders:KnownProxies` = the NPM IP | ACA's hosting middleware is switched on by `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` |
| Trust list | Default loopback entries cleared (`KnownIPNetworks.Clear()` + `KnownProxies.Clear()`), then only the configured IPs | Cleared by the hosting layer; `ForwardLimit=1` keeps only the **rightmost** `X-Forwarded-For` entry |
| Why | The NPM LXC has a stable private IP | ACA ingress has no stable IP to list, and ingress is the only path to the container |
| App's own middleware | Registered and active | Dormant, because the config list is unset — so the two never double-apply |

**Rightmost entry** matters: a client can send its own `X-Forwarded-For: 1.2.3.4`, but ingress
*appends* the real peer address at the end. Taking the last entry means the spoofed prefix is
ignored. `CloudForwardedHeadersIntegrationTests` pins both halves: partitioning follows the
rightmost entry with the flag, and the header is ignored without it.

### 2.5 **systemd unit**, `EnvironmentFile`, and service hardening

A **systemd unit** is a declarative service definition (`/etc/systemd/system/karaokay-api.service`).
The parts used here:

- `[Unit]` orders the service after the network (`After=network-online.target`).
- `[Service] User=`/`Group=` drop privileges to the `karaokay` system user.
- `EnvironmentFile=` loads `KEY=VALUE` pairs from `/etc/karaokay/karaokay.env` into the process.
- `ExecStart=` is the command line.
- `Restart=always` + `RestartSec=5` restart a crashed process; migrations run at startup, so a
  restart is also the migrate step.
- `[Install] WantedBy=multi-user.target` is what `systemctl enable` wires into boot.

**Hardening directives** restrict what the process can do even if compromised:
`NoNewPrivileges` (no setuid escalation), `PrivateTmp` (private `/tmp`), `ProtectSystem=strict`
(the whole filesystem read-only except explicit paths), `ProtectHome`, `ReadWritePaths=` (the only
writable trees: media and the download cache), `ProtectKernelTunables`, `ProtectKernelModules`,
`ProtectControlGroups`, `RestrictSUIDSGID`, and `LockPersonality`.

`systemd-analyze verify <unit>` parses the unit and checks directive relationships without starting
it. The review ran it against a copy whose `ExecStart` is `/bin/true`, because the development
machine's `dotnet` is a snap install and `/usr/bin/dotnet` does not exist there; the LXC installs
the Microsoft package, whose path is `/usr/bin/dotnet`.

### 2.6 **EF Core provider** and why the SQL Server migrations live in their own assembly

An **EF Core provider** is the database-specific package behind the same `DbContext`: Npgsql for
PostgreSQL, `Microsoft.EntityFrameworkCore.SqlServer` for SQL Server/Azure SQL. The model is
provider-agnostic C#; the provider translates it and owns the migration history table.

A **migration** is a versioned schema change (`20261128183924_AddRoomLifecycle`), and a
**migrations assembly** is the assembly EF scans for them. EF Core records, inside every generated
migration, which `DbContext` type it belongs to. It filters discovered migrations **by context
type, not by folder**. Therefore two migration sets for the same `KaraokayDbContext` in one
assembly collide: `MigrateAsync` would see two histories against one database.

That is why `Karaokay.Migrations.SqlServer` is a separate project. It references the Infrastructure
project for `KaraokayDbContext`, carries its own `[DbContext]`/`[Migration]` attributes, and is
selected with `sqlServer.MigrationsAssembly(...)`. The model stays one `KaraokayDbContext`; only the
history is split.

A **filtered index** is an index with a `WHERE` predicate. Both providers support it with different
quoting: PostgreSQL `"ClosedAtUtc" IS NULL`, SQL Server `[ClosedAtUtc] IS NULL`. Slice 6 uses one to
make room codes unique only among *open* rooms (§5.4).

### 2.7 **Transient errors**, `EnableRetryOnFailure`, and the 61-second window

A **transient error** is a failure that is expected to succeed if retried: a dropped connection, a
failover, or — the case here — a paused serverless database waking up. Azure SQL's free tier
**auto-pauses** after 15 minutes idle; the first query during the wake fails with SQL error
**40613** ("database is not currently available") or **40197** (service error) for up to 60 seconds.

`EnableRetryOnFailure` wraps command execution in a retry loop. EF Core's delay before retry `n`
(zero-based) is:

```text
min( (2^n − 1) × (1 + rand(0, 0.1)) seconds , maxDelay )
```

`SqlServerResilience` chooses **9 retries** with a **10 s cap**. Summing the lower bound
(`rand = 0`) gives `0 + 1 + 3 + 7 + 10 + 10 + 10 + 10 + 10 = 61 s`, just past the documented 60 s
worst case. `MinimumCumulativeRetryWindow()` is unit-tested so a future "simplification" cannot
quietly drop below the budget. The transient set is EF Core's default, which already contains
40613/40197 — no custom error list is needed.

Retries make the wake *invisible*, not *fast*: the first request still waits. That is why the
client shows "Waking database…" rather than an error.

### 2.8 **Scale-to-zero**, `minReplicas`, and **sticky sessions**

**Scale-to-zero** means the platform runs no instance when there is no traffic. Azure Container
Apps expresses it as `minReplicas: 0`. The first request after idle must start a replica: pull (or
reuse) the image, boot .NET, run migrations, seed, rehydrate rooms, and only then listen. That is
the first cold-start layer (5–30 s).

**Sticky sessions** (Azure's `stickySessions: { affinity: 'sticky' }`) pin a client to the same
replica for the life of its session. SignalR's WebSocket and the in-memory `RoomRegistry` both
require it: a reconnect that landed on a different replica would find no room. Sticky sessions in
Container Apps also require `activeRevisionsMode: 'Single'`, because a revision swap with two live
revisions could split traffic.

`maxReplicas: 1` is not a cost tweak; it is the correctness condition ADR-001 established. The
in-memory registry and the single-writer playback authority are only coherent with one process.

### 2.9 **CORS** and the **preflight**

**CORS** (Cross-Origin Resource Sharing) is the browser rule that a page from origin A may call
origin B only if B explicitly allows A. An **origin** is scheme + host + port. The cloud SPA is on
`https://<swa>` and the API on `https://<aca>`, so every fetch and the SignalR negotiate are
cross-origin.

A **preflight** is the browser's `OPTIONS` request asking whether the real request is allowed. The
API answers from `Cors:AllowedOrigins` and allows credentials (`AllowCredentials`), which is needed
because SignalR's negotiate can carry cookies/credentials.

The self-host install is deliberately same-origin: the API serves `index.html` from `wwwroot`, so
`/stage`, `/remote`, `/api`, and `/hubs` all share one origin and production CORS is unused. The
allow-list still exists for local development, and one loopback origin survives the env-file
override (N4, harmless).

### 2.10 Azure vocabulary: Static Web Apps, Container Apps, GHCR

- **Azure Static Web Apps (SWA)** hosts static files with a free CDN and TLS: the Vite `dist/`,
  including `public/demo-tracks/*` and `staticwebapp.config.json`.
- **Azure Container Apps (ACA)** runs the API container on a Consumption plan with scale-to-zero,
  ingress, probes, and revisions.
- **Azure SQL** is the managed SQL Server; the free offer is `GP_S_Gen5_2` with
  `useFreeLimit: true`, `freeLimitExhaustionBehavior: 'AutoPause'`, and 32 GiB.
- **GHCR** (GitHub Container Registry) stores the image as `ghcr.io/<owner>/<repo>/api`. The
  Container App pulls anonymously once the package is public.

**Bicep** is Azure's declarative infrastructure language; `infra/azure/main.bicep` is the whole
deployment plus the outputs the workflow reads (`apiUrl`, `swaUrl`, `swaName`, `apiName`, SQL names).

### 2.11 **Filtered unique index** and why codes become reusable

A plain unique index on `Rooms.Code` means a closed room's code can never be minted again, because
the old row still exists. Slice 6 keeps history *and* recycles codes by making uniqueness
conditional:

```sql
CREATE UNIQUE INDEX "IX_Rooms_Code" ON "Rooms" ("Code") WHERE "ClosedAtUtc" IS NULL;
```

Only open rooms compete for a code. Closing a room (setting `ClosedAtUtc`) removes it from the
index, so the generator can hand the code out again. The four-letter alphabet
(`ABCDEFGHJKLMNPRSTUVWXYZ`, 23 letters) yields 23⁴ = **279,841** codes — finite, and therefore
worth protecting.

### 2.12 **Fixed-window rate limiting** and **partitioning**

A **fixed-window limiter** counts requests in a fixed interval (here 6 per 10 minutes) and rejects
over-limit requests with HTTP **429**. A **partition** is the key the counter belongs to; here it is
the client IP, so one guest cannot exhaust another's budget.

`RateLimitPartition.GetFixedWindowLimiter(remoteIp.ToString(), …)` builds one bucket per IP.
`QueueLimit = 0` means "reject immediately, never queue", and `AutoReplenishment = true` resets the
window on a timer. When `PermitLimit <= 0`, the policy returns `GetNoLimiter(...)` — a deliberate
off switch the Playwright lane uses.

All API policies (YouTube search, YouTube enqueue, room create) are registered in one
`AddApiRateLimiting` call with one `RateLimitRejection` handler, so every 429 has the same status,
`Retry-After`, and ProblemDetails shape.

### 2.13 **Idempotent provisioning**

**Idempotent** means "running it twice produces the same state as running it once". The provisioner
is idempotent in the ways that matter:

- `pct create` is skipped when the CTID already exists;
- the PostgreSQL password is read from the env file and reused, not regenerated;
- `CREATE ROLE`/`CREATE DATABASE` are guarded by existence checks (and `ALTER` aligns them);
- the env file and unit are rewritten from scratch, so duplicate lines cannot accumulate;
- apt and `pip install --upgrade` are naturally repeatable.

Why it matters: the operator *will* re-run it after a failure, and a non-idempotent provisioner
would either rotate the database password out from under the running app or leave duplicate
firewall rules.

### 2.14 **`changeOrigin`** and the same-origin dev proxy

Vite's dev server proxies `/api` and `/hubs` to the API so the browser only ever talks to
`http://localhost:5173`. By default Vite rewrites the `Host` header to the proxy target
(`changeOrigin: true`). Slice 6b sets **`changeOrigin: false`**, so the API receives the browser's
original `Host` — e.g. `192.168.1.50:5173`.

That single flag is what makes `npm run dev:lan` work: with no `PublicBaseUrl`, `BuildJoinUrl` falls
back to the request's scheme and host, so the QR encodes `http://192.168.1.50:5173/remote?code=…`,
an address a phone on the same LAN can actually open. It also keeps the phone's traffic same-origin
through the proxy, so the API stays loopback-bound and CORS is unchanged.

---

## 3. File-by-file tour

Paths are relative to the repo root. Only files Slice 6 added or materially changed are listed;
"why it exists" is the design reason, not a restatement of the name.

### 3.1 Server and core

| Path | Role | Why it exists |
|---|---|---|
| `src/apps/Karaokay.Api/Program.cs` | Host wiring | Chooses provider, cloud fail-fast, forwarded headers, SPA gate, startup order |
| `src/apps/Karaokay.Api/Features/RoomGarbageCollector.cs` | Hosted service | Closes idle rooms, persists `ClosedAtUtc`, evicts, frees the code |
| `src/apps/Karaokay.Api/Features/RoomLifecycleOptions.cs` | Options | 120/30 min budgets + 60 s sweep, validated at startup |
| `src/apps/Karaokay.Api/Features/RoomRateLimitOptions.cs` | Options | 6 rooms / 10 min; `PermitLimit <= 0` disables |
| `src/apps/Karaokay.Api/Features/RoomRegistry.cs` | In-memory state | `RoomState` gains the stage claim, activity clock, and "ever joined" flag |
| `src/apps/Karaokay.Api/Hubs/StageHub.cs` | SignalR hub | Claim evaluation under `CommandLock`, total denial, group cleanup, disconnect release |
| `src/apps/Karaokay.Api/Endpoints/RoomsEndpoints.cs` | REST | Rate-limited room create, 503 on exhaustion, `BuildJoinUrl` precedence |
| `src/apps/Karaokay.Api/Endpoints/ApiRateLimiting.cs` | Composition root | Registers every per-IP policy once, with one rejection handler |
| `src/apps/Karaokay.Api/Endpoints/RoomRateLimiting.cs` | Policy | Per-IP partition, no-op when disabled or no remote IP |
| `src/apps/Karaokay.Api/Endpoints/RateLimitRejection.cs` | Shared 429 | One status/`Retry-After`/ProblemDetails shape for all policies |
| `src/apps/Karaokay.Api/Endpoints/MediaEndpoints.cs` | Media routes | Returns structured 404 for all four routes when disabled |
| `src/apps/Karaokay.Api/Features/FeatureOptions.cs` | Flags | `EnableYouTubeIngestion`, `EnableMediaEndpoints` |
| `src/apps/Karaokay.Api/Features/QueueService.cs` | Queue engine | Calls `room.Touch()` at every command entry so activity is honest |
| `src/apps/Karaokay.Api/Features/RoomStateMapper.cs` | Rehydration | Marks a rehydrated room as previously joined |
| `src/apps/Karaokay.Api/appsettings.cloud.json` | Cloud profile | SQL Server, `MediaRoot=demo-tracks`, ingestion and media off |
| `src/apps/Karaokay.Api/appsettings.selfhost.json` | Self-host profile | PostgreSQL, ingestion on, public URL, media/yt-dlp paths |
| `src/core/Karaokay.Infrastructure/Persistence/DatabaseProviders.cs` | Provider names | One source of truth for `postgres`/`sqlserver`/`unset` |
| `src/core/Karaokay.Infrastructure/Persistence/SqlServerResilience.cs` | Retry tuning | 9 × 10 s ⇒ 61 s window, plus the tested formula |
| `src/core/Karaokay.Infrastructure/Persistence/ProviderIndexFilters.cs` | Filter SQL | Provider-specific quoting for both filtered indexes |
| `src/core/Karaokay.Infrastructure/Persistence/KaraokayModelCacheKeyFactory.cs` | EF cache key | Includes the provider so one process can host both models |
| `src/core/Karaokay.Infrastructure/Persistence/PostgresMigrations/` | Postgres history | The original four migrations, including `AddRoomLifecycle` |
| `src/core/Karaokay.Migrations.SqlServer/` | SQL Server history | Mirror migrations plus the design-time factory |
| `src/core/Karaokay.Contracts/Hubs/Dtos.cs` | Wire contract | Adds `HubErrorCodes.StageAlreadyClaimed` |
| `src/core/Karaokay.Contracts/Hubs/IStageHub.cs` | Hub contract doc | Documents the denial semantics clients may rely on |
| `Directory.Build.props` | Shared build props | Keeps `InvariantGlobalization=true` as the default |
| `src/apps/Karaokay.Api/Karaokay.Api.csproj` | API project | Overrides invariant mode to `false` for SqlClient |
| `src/apps/Karaokay.AppHost/Program.cs` | Aspire dev host | Secret parameter, no committed Postgres literal, `WaitFor` the DB |

### 3.2 Web client

| Path | Role | Why it exists |
|---|---|---|
| `src/clients/web/src/lib/coldStart.ts` | Pure timer | Four-second stage→database copy swap, dependency-free |
| `src/clients/web/src/lib/api/apiBaseUrl.ts` | URL helpers | Optional absolute API origin; empty means same-origin |
| `src/clients/web/src/lib/signalr/stageClient.ts` | Hub client | Uses `hubUrl()` so SignalR can go cross-origin |
| `src/clients/web/src/features/stage/songMedia.ts` | Media resolution | Demo GUIDs → static `/demo-tracks/…` in every mode |
| `src/clients/web/src/features/stage/stageClaim.ts` | Claim controller | Fresh denial never retries; resync denial retries 2× at 30 s |
| `src/clients/web/src/features/stage/stageJoinedSnapshot.ts` | Restore path | One place where any `JoinedRoom` snapshot becomes live |
| `src/clients/web/src/features/stage/useStageRoom.ts` | Stage state | Wires hub errors, snapshots, claim retries, and clock sync |
| `src/clients/web/src/features/stage/StageShell.tsx` | Stage UI | Mounts the veil and the dismissible claim notice |
| `src/clients/web/src/components/ColdStartVeil.tsx` | Presentation | Non-blocking branded overlay, `role="status"` |
| `src/clients/web/src/features/remote/RemoteApp.tsx` | Phone shell | Same veil while joining |
| `src/clients/web/src/features/remote/LibraryTab.tsx` | Phone REST | Catalog fetch through `apiUrl` |
| `src/clients/web/src/features/remote/LobbyView.tsx` | Phone QR | QR image through `apiUrl` |
| `src/clients/web/src/vite-env.d.ts` | Types | Declares `VITE_API_BASE_URL` |
| `src/clients/web/public/staticwebapp.config.json` | SWA config | Cache headers, SPA fallback exclusions, `.opus` MIME |
| `src/clients/web/vite.config.ts` | Dev/preview proxy | `changeOrigin: false` for LAN QR correctness |
| `src/clients/web/package.json` | Scripts | Adds `dev:lan` and the live e2e lane |
| `src/clients/web/playwright.config.ts` | Offline lane | Ignores the live spec, disables the room limiter |
| `src/clients/web/playwright.live.config.ts` | Live lane | No `webServer`; `LIVE_DEMO_URL` target |
| `src/clients/web/e2e/live-demo-smoke.spec.ts` | Live smoke | 90 s cold boot, join/queue/play, zero-egress probe |
| `src/clients/web/e2e/selfhost-production.spec.ts` | Production smoke | Real bundle, DB-less API, QR decode, second-context join |

### 3.3 Infrastructure, Azure, and workflows

| Path | Role | Why it exists |
|---|---|---|
| `infra/azure/main.bicep` | Whole cloud stack | Free SKUs, one replica, sticky sessions, probes, secretRef |
| `infra/azure/api.Dockerfile` | Cloud image | SDK build → `aspnet:10.0`, demo tracks in image, non-root |
| `.dockerignore` | Build context | Keeps `bin/obj/node_modules/dist/wwwroot` out of the image |
| `.github/workflows/deploy-demo.yml` | Manual deploy | GHCR push → bicep → SWA build/upload → health poll |
| `.github/workflows/live-smoke.yml` | Weekly smoke | Mondays 12:00 UTC, gated on `LIVE_DEMO_URL` |
| `.github/workflows/ci.yml` | CI | Adds the `shellcheck` step over all shell scripts |

### 3.4 Scripts and self-host

| Path | Role | Why it exists |
|---|---|---|
| `scripts/proxmox/create-karaokay-lxc.sh` | Host-side creator | Prompts, downloads template, creates unprivileged CT, pushes provisioner |
| `scripts/proxmox/provision-karaokay.sh` | In-LXC provisioner | Packages, runtime, user, PostgreSQL, env file, firewall, unit |
| `scripts/proxmox/karaokay-api.service` | Unit source | Hardened systemd definition, byte-identical to the heredoc |
| `scripts/deploy-selfhost.sh` | Workstation deploy | Publish + build + rsync + restart + health poll |
| `docs/self-hosting.md` | Operator guide | The actual runbook, cost table, and manual checklist |

### 3.5 Tests

| Path | Lane |
|---|---|
| `src/tests/Karaokay.UnitTests/StageHubJoinTests.cs` | Unit — claim and denial contract |
| `src/tests/Karaokay.UnitTests/RoomGarbageCollectorTests.cs` | Unit — idle budgets and eviction |
| `src/tests/Karaokay.UnitTests/SqlServerResilienceTests.cs` | Unit — retry arithmetic |
| `src/tests/Karaokay.IntegrationTests/HostStartupValidationTests.cs` | Integration (local) — fail-fast and provider validation |
| `src/tests/Karaokay.IntegrationTests/CloudIsolationIntegrationTests.cs` | Docker — cloud profile isolation |
| `src/tests/Karaokay.IntegrationTests/CloudForwardedHeadersIntegrationTests.cs` | Integration (local) — ACA rightmost-entry trust |
| `src/tests/Karaokay.IntegrationTests/ProviderMatrixTestsBase.cs` | Docker — shared two-provider facts |
| `src/tests/Karaokay.IntegrationTests/SqlServerRetryIntegrationTests.cs` | Docker — simulated auto-pause |
| `src/tests/Karaokay.IntegrationTests/RoomLifecycleIntegrationTests.cs` | Docker — close → evict → reuse |
| `src/tests/Karaokay.IntegrationTests/RoomRateLimitIntegrationTests.cs` | Docker — 429 contract |
| `src/tests/Karaokay.IntegrationTests/SelfHostingIntegrationTests.cs` | Integration (local) — CORS and fallback |
| `src/tests/Karaokay.IntegrationTests/QrJoinUrlTests.cs` | Integration (local) — forwarded headers and precedence |
| `src/tests/Karaokay.IntegrationTests/SelfHostingScriptsTests.cs` | Integration (local) — unit/provisioner parity |
| `src/tests/Karaokay.IntegrationTests/AppHostConfigurationTests.cs` | Mixed — no literal, volume seam, Docker boot |
| `src/tests/Karaokay.ArchitectureTests/ArchitectureRules.cs` | Architecture — SQL migrations assembly guardrail |

---

## 4. Server deep dive

`Program.cs` is 256 lines and now carries the whole mode-selection story. Read it top to bottom once
and the rest of the server follows. The order is deliberate: options and services, then CORS, then
the provider decision, then forwarded headers, then middleware registration, then routes, then the
database startup work, then `Run()`.

### 4.1 Mode selection, step by step

The first question is *which database*. Three values drive it:

```csharp
var connectionString = builder.Configuration.GetConnectionString("Karaokay");
var databaseProvider = builder.Configuration[DatabaseProviders.ConfigurationKey];
```

`DatabaseProviders.ConfigurationKey` is the literal `"Database:Provider"`. The class exposes the
`Postgres`/`SqlServer` names plus three predicates: `IsSqlServer` (case-insensitive match),
`IsPostgres` (blank **or** `postgres`), and `IsKnown` (either). Unset therefore means PostgreSQL —
the compatibility promise to every existing machine, the Aspire AppHost, and the self-host install —
and `SQLServer` in an env file is not a trap.

Before provider selection, the cloud profile gets a hard gate:

```csharp
if (builder.Environment.IsEnvironment("cloud") && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "The 'cloud' hosting environment requires ConnectionStrings:Karaokay. Set "
        + "ConnectionStrings__Karaokay in the deployment; refusing to start without a database.");
}
```

Why fail fast instead of running a graceful in-memory demo? Because a public URL that silently loses
every room on restart looks like data loss and hides a misconfigured deployment. A missing
environment variable should be a loud, actionable startup failure, and the Container App's startup
probe keeps traffic off the replica until the process is actually listening.

The second gate catches typos:

```csharp
if (!string.IsNullOrWhiteSpace(connectionString) && !DatabaseProviders.IsKnown(databaseProvider))
{
    throw new InvalidOperationException(
        $"Unknown {DatabaseProviders.ConfigurationKey} value '{databaseProvider}'. Supported values "
        + $"are '{DatabaseProviders.Postgres}' and '{DatabaseProviders.SqlServer}', or leave the key "
        + "unset for the PostgreSQL default.");
}
```

Notice the condition: **only when a connection string is configured**. A dev machine with no database
at all (`npm run dev` fallback mode, Playwright) is legal; a machine that *has* a database but an
unknown provider is a misconfiguration. This is exactly the combination the re-audit noticed had no
test, and `HostStartupValidationTests` now covers it (commit `0c66abf`, see §9.2).

### 4.2 The provider branch

Once a connection string exists, the `DbContext` is registered with provider-specific migrations and,
for SQL Server, the retry policy:

```csharp
builder.Services.AddDbContext<KaraokayDbContext>(options =>
{
    if (DatabaseProviders.IsSqlServer(databaseProvider))
    {
        options.UseSqlServer(
            connectionString,
            sqlServer =>
            {
                sqlServer.MigrationsAssembly(KaraokayDbContextFactory.SqlServerMigrationsAssembly);
                SqlServerResilience.Configure(sqlServer);
            });
    }
    else
    {
        options.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsAssembly(
                typeof(KaraokayDbContext).Assembly.GetName().Name));
    }
});
```

Three details worth slowing down for:

1. **The migration assembly is a parameter of the provider call**, not a global setting. PostgreSQL
   uses the Infrastructure assembly's own name; SQL Server uses the constant on
   `KaraokayDbContextFactory`, which is the `Karaokay.Migrations.SqlServer` assembly.
2. **The model is untouched.** `KaraokayDbContext` builds one entity graph and asks
   `ProviderIndexFilters` for the right `HasFilter` SQL. There is no `if (sqlserver)` in the domain.
3. **Retries are SQL Server only.** Npgsql has its own transient strategy, but the auto-pause problem
   is an Azure SQL problem, so the tuned budget lives behind `SqlServerResilience.Configure`.

The architecture test `ArchitectureRules.SqlServerMigrationsAssemblyHasOnlyPersistenceDependencies`
guards the boundary: the SQL migrations project may reference the Infrastructure/EF world, but not
the API, domain, application, contracts, importer, or Npgsql. Without that rule, a future migration
could quietly pull a domain type into a project that `dotnet ef` must be able to load on its own.

### 4.3 Startup order: migrate, seed, rehydrate, then listen

`app.Run()` is not called until the database work finishes, which is what makes the 310 s probe
budget meaningful:

```csharp
if (!string.IsNullOrWhiteSpace(connectionString))
{
    await ApplyDatabaseStartupAsync(app).ConfigureAwait(false);
}

app.Run();

static async Task ApplyDatabaseStartupAsync(WebApplication app)
{
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<KaraokayDbContext>();

    var pending = (await database.Database.GetPendingMigrationsAsync().ConfigureAwait(false)).ToList();
    StartupLog.ApplyingMigrations(app.Logger, pending.Count);

    await database.Database.MigrateAsync().ConfigureAwait(false);

    var library = app.Services.GetRequiredService<MediaLibrary>();
    await DemoSongSeeder
        .SeedAsync(database, library, app.Logger, CancellationToken.None)
        .ConfigureAwait(false);

    await app.Services
        .GetRequiredService<RoomRehydrator>()
        .RehydrateAsync(CancellationToken.None)
        .ConfigureAwait(false);
}
```

Pending migrations are logged before applying, so a slow boot explains itself. `MigrateAsync` is the
call that can legitimately block for 61 s on a paused database. Seeding reads `MediaRoot`
(`demo-tracks` in cloud ⇒ `/app/demo-tracks` in the image — a seed source, not a route; the library
path at home). Rehydration rebuilds the registry, and a rehydrated room starts with **no** stage
claim, because the old WebSocket is gone and keeping it would lock the room to a dead connection.

Why does this order matter? Because a request that arrives mid-startup must not observe a half-built
world. Kestrel is not listening yet, so the platform's probe simply fails and retries. There is no
database health check on `/healthz` by design — it reports process liveness only; readiness is "the
process got through startup and started listening".

### 4.4 The stage claim in `JoinRoom`

`StageHub.JoinRoom` is the heart of Slice 6a's hardening. Read it in two passes: the cleanup pass,
then the claim pass.

The method validates the code and role, finds the room, and detaches from any *previous* room first.
Then it takes the room's command lock — the same lock the queue, playback, and the idle collector
take:

```csharp
await room.CommandLock.WaitAsync(Context.ConnectionAborted).ConfigureAwait(false);
try
{
    // The collector may have evicted the room while this join waited for the lock.
    if (!ReferenceEquals(_registry.Find(code), room))
    {
        return new JoinAck(false, null, HubErrorCodes.RoomNotFound);
    }

    var displayName = NormalizeDisplayName(request.DisplayName);
    var role = RoomRoles.Normalize(request.Role);
    var previousParticipant = room.RemoveParticipant(Context.ConnectionId);
    var identityChanged = previousParticipant is not null
        && (!string.Equals(previousParticipant.Role, role, StringComparison.Ordinal)
            || !string.Equals(previousParticipant.DisplayName, displayName, StringComparison.Ordinal));
    if (identityChanged)
    {
        room.Touch(DateTime.UtcNow);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, room.Code).ConfigureAwait(false);
        await Clients.Group(room.Code)
            .ParticipantLeft(previousParticipant!.DisplayName, room.GuestCount)
            .ConfigureAwait(false);
    }
    ...
```

Four things are happening:

1. **Re-check identity under the lock.** The collector may have removed the room between `Find` and
   `WaitAsync`; a `ReferenceEquals` check catches that and returns `RoomNotFound`.
2. **Remove the old participant unconditionally.** A connection has exactly one membership.
3. **Detect an identity/role change** and, if so, remove the connection from the group and announce
   `ParticipantLeft` *before* re-evaluating the join. This is the fix that stops a former guest from
   lingering as a ghost subscriber after a denied stage upgrade.
4. **Touch the room** so a join counts as activity.

Then the claim:

```csharp
if (participant.IsStage && room.HasOtherStage(Context.ConnectionId))
{
    await SendErrorAsync(
            HubErrorCodes.StageAlreadyClaimed,
            "Another stage is already connected to this room.")
        .ConfigureAwait(false);
    LogStageClaimDenied(_logger, room.Code, Context.ConnectionId);
    return new JoinAck(false, null, HubErrorCodes.StageAlreadyClaimed);
}

if (participant.IsStage)
{
    if (!room.TryRegisterStage(participant))
    {
        await SendErrorAsync(
                HubErrorCodes.StageAlreadyClaimed,
                "Another stage is already connected to this room.")
            .ConfigureAwait(false);
        return new JoinAck(false, null, HubErrorCodes.StageAlreadyClaimed);
    }
}
else
{
    room.UpsertParticipant(participant);
}
```

The denial path is intentionally boring: send the error, return the failed ack, and **return**.
Nothing below it runs. There is no `SetMembership`, no `Groups.AddToGroupAsync`, and no
`JoinedRoom` snapshot. That is the "denial is total" contract, and it is why a later command from
that connection fails `NotJoined` — `RequireRoomAsync` looks up membership, finds none, sends
`NotJoined`, and throws.

The `TryRegisterStage` failure is labelled "defensive" in the code. `HasOtherStage` and
`TryRegisterStage` both take `SyncRoot`, and the caller holds `CommandLock`, so a legitimate path
cannot interleave. It exists so that a non-hub caller using `UpsertParticipant` cannot half-register
a stage: `UpsertParticipant` routes stage participants through `TryRegisterStage` and throws rather
than silently stealing or overwriting the claim.

On success the sequence is the ordinary join: mark ever-joined, set membership, add to the group,
send the caller a full snapshot, announce `ParticipantJoined` to the others, and return a successful
`JoinAck` with the new session token.

`OnDisconnectedAsync` is the release path:

```csharp
public override async Task OnDisconnectedAsync(Exception? exception)
{
    var membership = _registry.RemoveMembership(Context.ConnectionId);
    if (membership is not null)
    {
        var room = _registry.Find(membership.RoomCode);
        var left = room?.RemoveParticipant(Context.ConnectionId);
        if (room is not null && left is not null)
        {
            room.Touch(DateTime.UtcNow);
            await Clients.Group(room.Code)
                .ParticipantLeft(left.DisplayName, room.GuestCount)
                .ConfigureAwait(false);
            ...
```

`RemoveParticipant` frees the claim when the removed participant is the stage, so the next stage
join succeeds. A disconnect also touches the room, which matters for the GC: a room whose stage just
closed should not look perpetually "active".

### 4.5 `RoomState`: one claim, two clocks, one flag

`RoomState` keeps three pieces of Slice 6 state alongside the Slice 3/4 fields: `_stageConnectionId`
(the claim), `_lastActivityUtc` (the GC clock), and `_hasEverHadParticipant` (which budget applies).
They are read through `SyncRoot`-guarded properties and mutated by small methods:
`TryRegisterStage` (claim if free or already ours), `HasOtherStage` (a *different* connection holds
it), `RemoveParticipant` (clears the claim if it was the stage), `UpsertParticipant` (guest only;
stage routes through `TryRegisterStage`), `Touch`, `NoteParticipantJoined`, and `MarkEverJoined`
(rehydration sets the flag without inventing history).

`TryRegisterStage` is the load-bearing one: under `SyncRoot`, it returns `false` when a claim exists
for a **different** connection id; otherwise it records the claim and the participant and returns
`true`. The connection-id comparison is why the *same* stage reconnecting with the same connection id
is idempotent (it is the same claim), while a different connection is refused.

### 4.6 `RoomGarbageCollector`: a sweep that re-checks everything

The collector is a `BackgroundService` with a `PeriodicTimer`. The public constructor injects
`TimeProvider.System` and the configured interval; an `internal` constructor takes both explicitly
so tests can drive a fake clock and a zero-ish cadence without sleeping.

```csharp
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    using var timer = new PeriodicTimer(_sweepInterval);
    try
    {
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await CollectAsync(stoppingToken).ConfigureAwait(false);
        }
    }
    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
    {
        // Host shutdown.
    }
}
```

`CollectAsync` iterates `_registry.ActiveCodes`, and for each room takes the **room's** `CommandLock`.
It then re-checks three things before closing:

- `ReferenceEquals(_registry.Find(code), room)` — the room may have been evicted or replaced while
  waiting for the lock.
- `Participants.Count > 0` — a join may have landed while waiting. A live room is never closed.
- `IsIdle(room, nowUtc)` — the budget check.

Only then does it persist and evict:

```csharp
await PersistClosedAsync(room, nowUtc, cancellationToken).ConfigureAwait(false);
_registry.Remove(code);
closed++;
LogRoomClosed(_logger, room.Code, room.Id);
```

**Persist before evict** is the order for the same reason Slice 4 persists before broadcast: the
database is the cold-restart truth. If the process dies between the two, the code is still
uniquely owned by a row with `ClosedAtUtc` set, so a restart will not mint a duplicate; the evicted
room is simply gone from memory.

`PersistClosedAsync` is deliberately forgiving in four ways: no database (fallback mode) is a
no-op; a missing row is a no-op; an already-closed row (`row.ClosedAtUtc is not null`) is a no-op;
and a save failure is caught by the outer `catch`, logged as a warning, and the room stays live —
**fail-open**, so a database hiccup cannot silently delete a live party. The next sweep retries.

The budget split is the interesting product decision:

```csharp
internal bool IsIdle(RoomState room, DateTime nowUtc)
{
    var idle = nowUtc - room.LastActivityUtc;
    var budget = TimeSpan.FromMinutes(
        room.HasEverHadParticipant
            ? _options.JoinedRoomIdleMinutes
            : _options.NeverJoinedRoomIdleMinutes);

    return idle >= budget;
}
```

A room someone actually used gets 120 minutes of quiet before closing. A room that was created and
abandoned (a `/stage` load that never joined) gets 30. Why two budgets? Because the two behaviors
have different costs: closing a real party too early is a visible bug, while letting abandoned
creations pin codes for two hours burns the finite space. The shorter budget targets exactly the
abuse case.

`RoomLifecycleOptions` makes all three knobs configurable and validated:

```csharp
builder.Services
    .AddOptions<RoomLifecycleOptions>()
    .Bind(builder.Configuration.GetSection(RoomLifecycleOptions.SectionName))
    .Validate(options => options.JoinedRoomIdleMinutes > 0, ...)
    .Validate(options => options.NeverJoinedRoomIdleMinutes > 0, ...)
    .Validate(options => options.SweepIntervalSeconds > 0, ...)
    .ValidateOnStart();
```

`ValidateOnStart` turns a nonsense config (`SweepIntervalSeconds = 0`) into a startup failure rather
than an infinite loop or a timer that never ticks.

### 4.7 Rate limiting: one composition, one 429

Room creation is an unauthenticated write: it inserts a row and reserves an in-memory code. On a
public URL that is an abuse surface, so `POST /api/rooms` chains
`.RequireRateLimiting(RoomRateLimiting.CreatePolicy)` and advertises both the 429 and 503
ProblemDetails responses. The policy itself partitions on the client IP:

```csharp
if (!options.Enabled)
{
    return RateLimitPartition.GetNoLimiter("rooms-create-disabled");
}

if (context.Connection.RemoteIpAddress is not { } remoteIp)
{
    return RateLimitPartition.GetNoLimiter("no-remote-ip");
}

return RateLimitPartition.GetFixedWindowLimiter(
    remoteIp.ToString(),
    _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = options.PermitLimit,
        Window = options.Window,
        QueueLimit = 0,
        AutoReplenishment = true,
    });
```

Three edge cases are handled by construction:

- **Disabled** (`PermitLimit <= 0`) returns a no-op partition, not a limiter with zero permits.
  This is the Playwright switch; otherwise a long room-flow spec would exhaust one bucket.
- **No remote IP** (some tests, in-process hosts) also returns a no-op. Rejecting an unknown IP
  would make the endpoint unusable in those hosts.
- **QueueLimit = 0** means the seventh request in a window gets a 429 immediately rather than
  waiting. A queued room creation would just time out in a browser tab.

The shared rejection handler is what makes the 429 a *contract* rather than a status code. Two
details carry it: `Retry-After` is filled from the lease's `MetadataName.RetryAfter`, and the
wording is selected from the **policy name**, not the request path:

```csharp
if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
{
    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(
            retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
}

var policyName = context.HttpContext.GetEndpoint()?
    .Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
var roomCreation = string.Equals(policyName, RoomRateLimiting.CreatePolicy, StringComparison.Ordinal);
```

A route change or a proxy must not silently change the 429 body. `ApiRateLimiting` is the single
registration point, so the room and YouTube policies cannot drift by registration order.

`RoomsEndpoints` also handles the genuine exhaustion case: if `RoomService.CreateRoomAsync` throws
`InvalidOperationException` (no code left), the endpoint returns **503** with a ProblemDetails title
"Room code space exhausted". That is a different failure from 429: the caller was not too fast, the
server ran out of codes.

### 4.8 Cloud isolation: four routes that must 404

The cloud profile sets `Features:EnableMediaEndpoints=false`. Every media handler consults the flag
and returns the same structured response:

```csharp
private static IResult MediaDisabled() => Results.Problem(
    statusCode: StatusCodes.Status404NotFound,
    title: "Media endpoints disabled",
    detail: "Media endpoints disabled on this deployment.");
```

The four routes are `instrumental`, `vocals`, `lyrics`, and `video`. The catalog (`/api/songs`) and
the hub still work; the stage simply never asks the API for bytes, because `songMedia.ts` resolves
the three demo GUIDs to `/demo-tracks/<slug>/…` on the SPA origin.

Why 404 rather than 403? Because the route genuinely does not exist in this deployment. A 403 would
imply "you are not allowed", which invites retries and suggests credentials could help. A 404 is the
honest answer and matches the "static assets only" story.

This is provable in two independent ways:

- `CloudIsolationIntegrationTests.MediaEndpointsReturn404ProblemDetails` boots the real host in the
  cloud profile against SQL Server and asserts all four routes.
- `live-demo-smoke.spec.ts` records request pathnames during playback and asserts the API media list
  is empty while the static stems and lyrics were fetched.

The image still copies `src/clients/web/public/demo-tracks` to `/app/demo-tracks`, because the
startup seeder reads that folder to populate the `Songs` table. That is an in-container seed source,
not a route. `.dockerignore` additionally excludes `src/apps/Karaokay.Api/wwwroot/` so a dirty
workstation cannot inject song bytes into the cloud image (re-audit m2).

### 4.9 Self-host: forwarded headers, the SPA gate, and the custom fallback

The self-host block is guarded by one configuration list. §2.4 defines the *why* (trusted proxies,
rightmost entry, why cloud differs); this is the code that implements the self-host half:

```csharp
var knownProxies = builder.Configuration
    .GetSection("ForwardedHeaders:KnownProxies")
    .Get<string[]>()
    ?? [];

if (knownProxies.Length > 0)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor
            | ForwardedHeaders.XForwardedProto
            | ForwardedHeaders.XForwardedHost;

        foreach (var proxy in knownProxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }
    });
}
```

Both the options registration and the middleware are conditional on that list being non-empty:

```csharp
if (knownProxies.Length > 0)
{
    app.UseForwardedHeaders();
}
```

That conditional is a feature, not a shortcut: dev, tests, and cloud keep their own scheme/host/IP,
and in cloud the list is unset, so this whole block stays dormant while ACA's hosting middleware does
the job — no double-apply (§2.4 contrasts the two trust models). `IPAddress.Parse` throwing on a
malformed value is also intentional: a typo in `ForwardedHeaders__KnownProxies__0` should fail
startup, not ship a QR code full of `127.0.0.1`.

Order matters. The middleware is registered first so **CORS sees the public origin** and the per-IP
room limiter partitions on the **real client IP**, not the NPM LXC's address:

```csharp
if (knownProxies.Length > 0)
{
    app.UseForwardedHeaders();
}

if (serveSpa)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.UseCors();
app.UseRateLimiter();
```

`serveSpa` is set from `File.Exists(spaIndexPath)`, where `spaIndexPath` is
`Path.Combine(app.Environment.ContentRootPath, "wwwroot", "index.html")` — not from
`IsEnvironment("selfhost")`. That is deliberate: if the file is absent (dev, tests, cloud, a publish
without the SPA) the static/fallback pipeline is not registered and behavior is byte-identical to
before; if a future environment also ships a `wwwroot`, it gets the SPA for free. The self-host
Playwright spec exploits this by building a real bundle into a temp content root, so the gate is
exercised exactly as production does.

The fallback is **custom**, and the difference from `MapFallbackToFile("index.html")` is significant:

```csharp
app.MapFallback(async (HttpContext context) =>
{
    if (context.Request.Path.StartsWithSegments("/api")
        || context.Request.Path.StartsWithSegments("/hubs"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(spaIndexPath).ConfigureAwait(false);
});
```

`MapFallback(RequestDelegate)` without a pattern is still the `{*path:nonfile}` route, so it does
**not** match paths that look like files — `/foo.bar` never reaches this delegate and stays 404.
Everything else is segment-aware:

| Request | Result | Why |
|---|---|---|
| `/stage`, `/remote`, `/lobby` | `index.html` | client-side routes |
| `/apifoo`, `/hubsX` | `index.html` | `StartsWithSegments` matches whole segments, not prefixes |
| `/api/unknown`, `/hubs/unknown` | 404 | API surface stays JSON/ProblemDetails, never HTML |
| `POST /unknown` | 405 | only GET/HEAD may receive the shell |
| `/foo.bar` | 404 | `{*path:nonfile}` excludes dotted paths (documented N3) |

The spec said `MapFallbackToFile("index.html")`; the delivered code is the custom delegate above.
Both spec→delivery reconciliations — this one and `ClearForwardedHeaders()`, which does not exist on
.NET 10 — are recorded in §8.5.

Finally, note what is *not* in the pipeline: no `UseHttpsRedirection`, no HSTS. NPM terminates TLS.
Inside the LXC, a redirect would bounce between proxy and app, and HSTS from a plain-HTTP origin is
meaningless. `Request.Scheme` becomes `https` because of `X-Forwarded-Proto`, which is the only
place TLS should be represented.

---

## 5. Contracts deep dive

Slice 6 changed several contracts: one hub denial, one database index, one set of configuration
keys, and one QR URL rule. Treat each as something another component is allowed to depend on.

### 5.1 The denial is a pair of messages, not a status code

A denied stage join receives two things, because SignalR gives the client two independent channels:

```csharp
await SendErrorAsync(
        HubErrorCodes.StageAlreadyClaimed,
        "Another stage is already connected to this room.")
    .ConfigureAwait(false);
return new JoinAck(false, null, HubErrorCodes.StageAlreadyClaimed);
```

- **The invocation return value** is `JoinAck { Success = false, SessionToken = null, Reason =
  "StageAlreadyClaimed" }`. A client that awaits `JoinRoom` sees it.
- **The pushed error** is `HubError(HubErrorDto("StageAlreadyClaimed", …))`. A client that only
  listens to `HubError` sees it.

Both describe the same event. The web client handles both, and deliberately tolerates seeing both
for one denial (`stageClaim.ts` ignores a duplicate while a retry is in flight or already queued).

Equally important is what a denial does **not** include:

- no `JoinedRoom` snapshot — a snapshot is membership-grade disclosure;
- no participant record — `RequireRoomAsync` will fail `NotJoined` on every later command;
- no group subscription — the connection receives no room broadcasts.

`IStageHub.JoinRoom` documents this contract in XML docs, and `SignalRContractTests` checks the
method-name mirror in TypeScript. The denial is therefore testable with one join plus one follow-up
invocation, which is exactly what `StageHubJoinTests` does.

### 5.2 `HubErrorCodes` is the wire vocabulary

`src/core/Karaokay.Contracts/Hubs/Dtos.cs` keeps the codes as constants:

| Constant | Value | Meaning in Slice 6 |
|---|---|---|
| `ForbiddenRole` | `"ForbiddenRole"` | Guest invoked a stage-only method |
| `RoomNotFound` | `"RoomNotFound"` | No live room for the code |
| `NotJoined` | `"NotJoined"` | Command before join, or a denied connection trying again |
| `InvalidRequest` | `"InvalidRequest"` | Malformed code/role/display name |
| `YouTubeDisabled` | `"YouTubeDisabled"` | Cloud profile has ingestion off |
| `NotFound` | `"NotFound"` | Song/queue item missing |
| `DownloadUnavailable` | `"DownloadUnavailable"` | Coalescing race; retry |
| `QueueFull` | `"QueueFull"` | Bounded worker/caps rejected it |
| `StageAlreadyClaimed` | `"StageAlreadyClaimed"` | Another stage owns the room |

The last one is the Slice 6 addition. It is a **string contract**, not an enum, because it travels
through the JSON hub protocol and the generated TypeScript mirror; adding a constant is a
compatible change, renumbering an enum would not be.

The client mirror lives in `src/clients/web/src/lib/signalr/protocol.ts`
(`HUB_ERROR_CODES.StageAlreadyClaimed`) and is compile-checked against the C# by
`SignalRContractTests`.

### 5.3 Configuration keys are a contract too

Slice 6's "API" is partly its configuration. These keys are read by code and written by deployment
artifacts, so changing a name breaks a deployment, not just a call site.

| Key | Read by | Cloud value | Self-host value |
|---|---|---|---|
| `Database:Provider` | `Program.cs` | `sqlserver` | `postgres` (or unset) |
| `ConnectionStrings:Karaokay` | `Program.cs` | ACA secret via `secretRef` | env file, loopback PostgreSQL |
| `ASPNETCORE_ENVIRONMENT` | host | `cloud` | `selfhost` |
| `Features:EnableYouTubeIngestion` | hub/endpoints | `false` | `true` |
| `Features:EnableMediaEndpoints` | `MediaEndpoints` | `false` (absent ⇒ true) | default `true` |
| `PublicBaseUrl` | `BuildJoinUrl` | SWA origin | `https://karaokay.delvserv.duckdns.org` |
| `Cors:AllowedOrigins` | `Program.cs` | SWA origin (two indices) | public origin + loopback |
| `ForwardedHeaders:KnownProxies` | `Program.cs` | unset (dormant) | NPM LXC IP |
| `RoomLifecycle:*` | GC options | defaults 120/30/60 | defaults 120/30/60 |
| `RoomRateLimit:*` | room limiter | defaults 6/10 | defaults 6/10 |
| `MediaRoot` | `MediaLibrary` | `demo-tracks` | `/opt/karaokay/media/library` |
| `YtDlp:*` | ingestion | unused | venv executable + cache |

Two subtleties:

- **`Features:EnableMediaEndpoints` defaults to `true` in the class**, so only the cloud profile
  needs to say `false`. A missing key at home must not accidentally disable media.
- **Configuration arrays merge by index**, not by replacement. That is why the cloud bicep sets both
  `Cors__AllowedOrigins__0` and `__1` to the SWA origin: index 0 replaces `localhost:5173` and index
  1 replaces `127.0.0.1:5173` from `appsettings.cloud.json`, leaving an SWA-only production list.
  The self-host env file sets only `__0`, so `127.0.0.1:5173` survives — the documented N4 nit.

### 5.4 The room-code index is a behavioral contract

The migration drops the old unique index and recreates it filtered:

```csharp
migrationBuilder.DropIndex(
    name: "IX_Rooms_Code",
    table: "Rooms");

migrationBuilder.CreateIndex(
    name: "IX_Rooms_Code",
    table: "Rooms",
    column: "Code",
    unique: true,
    filter: "\"ClosedAtUtc\" IS NULL");
```

The SQL Server mirror is identical except for `filter: "[ClosedAtUtc] IS NULL"` and the
`[DbContext]`/`[Migration]` attributes that pin it to `KaraokayDbContext`. Both carry the same
migration id `20261128183924_AddRoomLifecycle`, because they are two physical histories of the same
logical change.

What this index promises:

1. Two **open** rooms can never share a code.
2. Any number of **closed** rooms may share a code (with each other and with a new open room).
3. The generator can therefore re-mint a code after close without deleting history.

The `ClosedAtUtc` **column** predates 6a — the lifecycle column existed from Slice 3's schema. What
Slice 6a adds is the filtered predicate and the GC that actually sets the value. The provider matrix
proves both directions: `OpenRoomFilteredUniqueIndexAllowsCodeReuseAfterClose` and the `Songs.VideoId`
filter are exercised on PostgreSQL and SQL Server with the same assertions.

### 5.5 `BuildJoinUrl` precedence is the QR contract

The phone cannot open a relative URL, so the QR must encode an absolute one. `RoomsEndpoints` builds
it in one pure method:

```csharp
public static string BuildJoinUrl(
    string? publicBaseUrl,
    string requestScheme,
    string requestHost,
    string roomCode)
{
    var joinPath = $"/remote?code={roomCode}";
    var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
        ? $"{requestScheme}://{requestHost}"
        : publicBaseUrl.Trim().TrimEnd('/');

    return $"{baseUrl}{joinPath}";
}
```

The precedence is:

1. **`PublicBaseUrl`** if it is set and non-blank — a deliberate override. It is trimmed and its
   trailing slash removed, so `https://x/` and `https://x` produce the same URL.
2. **`Request.Scheme` + `Request.Host`** otherwise. Behind NPM those have been rewritten by
   forwarded headers, so the result is the public `https://…` URL.
3. In dev-LAN, forwarded headers are absent and the Vite proxy forwards the browser's `Host`, so the
   result is `http://<dev-LAN-IP>:5173/remote?code=…`.

This is why the two deployments configure different things: cloud sets `PublicBaseUrl` to the SWA
origin (never the API ingress), and self-host sets it to the DuckDNS origin *and* configures
`KnownProxies` as a belt-and-braces. Both paths are tested:
`QrJoinUrlTests.TrustedForwardedHeadersProduceThePublicJoinUrl` asserts the forwarded-header result
byte-for-byte, and `ConfiguredPublicBaseUrlWinsOverForwardedHeaders` asserts the override.

### 5.6 What did *not* change

Worth stating because it bounds the blast radius:

- `RoomSnapshot`, `QueueDelta`, `PlaybackStateDto`, `QueueAck`, and the client method names are
  unchanged. Slice 6 adds a denial reason, not a new snapshot shape.
- The queue/playback command set is unchanged. The claim is join-time state, not a command.
- The `lyrics.json` schema and the renderer decisions are untouched.
- `SignalRContractTests` still compares `IStageHub`/`IStageHubClient` to `protocol.ts`; the only
  addition is the `StageAlreadyClaimed` constant in both places.

---

## 6. Client deep dive

The web client had to learn three new tricks: talk to an API on another origin, show a branded wait
through two cold layers, and treat "another stage owns this room" as a normal state rather than a
crash.

### 6.1 `apiBaseUrl.ts`: one optional origin, every existing path preserved

The whole cross-origin story is one module:

```ts
export function createApiUrlHelpers(rawBaseUrl: string | undefined): ApiUrlHelpers {
  const baseUrl = normalizeApiBaseUrl(rawBaseUrl);

  const apiUrl = (path: string): string => {
    if (!path.startsWith('/') || path.startsWith('//')) {
      throw new TypeError(`API path must start with a single "/": ${path}`);
    }

    return baseUrl.length > 0 ? `${baseUrl}${path}` : path;
  };

  return {
    baseUrl,
    apiUrl,
    hubUrl: () => apiUrl('/hubs/stage'),
  };
}
```

`normalizeApiBaseUrl` trims, rejects non-http(s) values with one console warning, and strips trailing
slashes. An empty result means **same-origin**, which is why dev, `vite preview`, the offline
Playwright lane, and self-host are byte-identical to before: `apiUrl('/api/songs')` returns
`/api/songs`.

The guard against `//` is small but real: `//evil.example/x` is a protocol-relative URL, and a
"base URL" helper that accepted it would turn a typo into a request to another host.

`hubUrl()` is just `apiUrl('/hubs/stage')`, and `stageClient.ts` passes it to SignalR's
`.withUrl(hubUrl())`. That one change is what makes the cloud SPA connect directly to the Container
App instead of trying a same-origin `/hubs/stage` that the Static Web App does not host. Everything
else in the client — the `JoinedRoom` handler, the sequence guard, the method registrations — is
unchanged from Slice 3/4: a cross-origin SignalR connection is not a special mode, it is the same
client pointed at an absolute URL. With the variable unset, `hubUrl()` returns `/hubs/stage` and the
Vite proxy (`ws: true`) handles it as before.

Why an environment variable and not a runtime config file? Because the SPA is built *after* the API
is deployed (the Container App URL is a deployment output), and Vite inlines `VITE_API_BASE_URL` at
build time. The deploy workflow reads `apiUrl` from bicep outputs and builds the SPA with it. Baking
the URL into the image instead would be wrong: the SPA and the API are separate artifacts on
separate hosts.

### 6.2 `coldStart.ts` and `ColdStartVeil`: a timer, not a spinner heuristic

`coldStart.ts` is a pure state machine with no React and no timers it does not own:

```ts
export type ColdStartPhase = 'waking-stage' | 'waking-database';

export const COLD_START_DATABASE_AFTER_MS = 4_000;

export const COLD_START_LABELS: Readonly<Record<ColdStartPhase, string>> = {
  'waking-stage': 'waking the stage…',
  'waking-database': 'Waking database…',
};
```

`createColdStartTimer(onChange, databaseAfterMs)` starts in `'waking-stage'`, schedules a single
`setTimeout` for the database phase, and exposes `start`, `cancel`, `settle`, and `phase`.

Why four seconds? Because the two cold layers have different expected durations. A scaled-to-zero
container boots in roughly 5–30 s; a paused SQL database takes 30–60 s. Under four seconds the
honest message is "the stage is waking"; past it, the database is the likely reason. The exact
number is a product judgment, not a measurement, and it is a single exported constant so it can be
tuned in one place.

The component is presentation only:

```tsx
export function ColdStartVeil({ active }: ColdStartVeilProps) {
  const [phase, setPhase] = useState<ColdStartPhase | null>(null);

  useEffect(() => {
    if (!active) {
      setPhase(null);
      return undefined;
    }

    const timer = createColdStartTimer(setPhase);
    timer.start();
    return () => timer.cancel();
  }, [active]);

  ...
```

When the phase is null it renders nothing; otherwise it renders a `[data-coldstart]` status element
with the current label. `pointer-events: none` in CSS keeps the audio gate and the join form clickable
underneath — the veil must never be a modal that blocks the very interaction it is waiting on.
`role="status"` + `aria-live="polite"` makes the copy announce to screen readers without stealing
focus. `data-coldstart` is the test hook.

`StageShell` mounts it while the room is connecting, and `RemoteApp` mounts the same component while
the phone is joining. One component, two surfaces, identical copy.

The re-audit's m1 is worth noting here because it is a *client* bug: a stage that had been denied on
reconnect could stay visibly offline after the denial cleared, because a later snapshot was ignored
by stale state. The fix is `stageJoinedSnapshot.ts` (§6.4), not a change to the veil.

### 6.3 `stageClaim.ts`: two kinds of denial, two policies

The claim controller is the most intricate client code in the slice, because it distinguishes two
situations that look identical on the wire:

```ts
export const STAGE_CLAIM_RETRY_DELAY_MS = 30_000;
export const STAGE_CLAIM_MAX_RETRIES = 2;
```

- **A fresh page join denial** — someone opened `/stage?code=ABCD` while another stage is live. There
  is no reason to retry; the other stage is real. Show the notice, keep the local demo stage usable,
  stop.
- **A reconnect/resync denial** — this stage *was* live, its WebSocket dropped, the browser
  reconnected with a **new connection id**, and for roughly 30 s the server still sees the old
  connection as the room's stage. The new connection collides with its own stale claim. Retrying is
  correct, because the old connection will be reaped.

The controller's contract encodes that:

```ts
export interface StageClaimRetryController {
  /** A denial arrived. `wasLive` means this stage had already joined (resync/reconnect path). */
  denied(wasLive: boolean): void;
  /** The room membership was (re)established; clear the notice and cancel pending retries. */
  succeeded(): void;
  /** User dismissed the notice; cancel pending retries without retrying again. */
  dismiss(): void;
  /** Unmount cleanup; cancels timers without publishing another state. */
  cancel(): void;
  state(): StageClaimState;
}
```

`denied(true)` publishes `{ denied: true, retrying: true }` and schedules an attempt. `denied(false)`
publishes `{ denied: true, retrying: false }` and never schedules. The `generation` counter makes
cancellation race-safe: an attempt that completes after the user dismissed the notice sees a stale
generation and does nothing.

The retry itself is a re-join that marks the connection live on success:

```ts
const ack = await client.join(code, 'Stage', 'stage');
if (classifyStageJoinAck(ack) !== 'joined') {
  return false;
}

joinedRef.current = true;
sampler.start();
if (!disposed) {
  setStatus('live');
}
return true;
```

This is a **UX remedy, not a security bypass**. A fresh join still cannot displace a live stage, and
dismissing the notice cancels any pending retry. The bounded budget (2 attempts, 30 s apart) means
the worst case is ~60 s of a visible notice, which ADR-011 accepts explicitly.

### 6.4 `stageJoinedSnapshot.ts`: one restore path

A `JoinedRoom` snapshot can arrive from three sources: the initial join, a transport reconnect
(`StageClient.resync`), and the claim controller's retry re-join. Before the re-audit, each handler
had its own path, and one of them could leave `status` offline after a denial had cleared.

The fix is to funnel every snapshot through one function:

```ts
export function applyStageJoinedSnapshot(
  snapshot: RoomSnapshot,
  context: StageJoinedSnapshotContext,
): void {
  context.notePlaybackAnchor(snapshot.playback);

  const claim = context.claim();
  const claimState = claim?.state();
  if (claimState?.denied && !claimState.retrying) {
    return;
  }

  if (context.isDisposed()) {
    return;
  }

  claim?.succeeded();
  context.setLive();
  context.setRoom((current) => applySnapshot(current, snapshot));
}
```

The middle condition is the subtle one. A snapshot proves *this connection is the room's registered
stage* — the server never sends one to a denied caller. So an accepted snapshot should resolve a
prior denial. But a **fresh** denial (`denied && !retrying`) must ignore a late snapshot: it could be
a stale in-flight message from before the denial, and honoring it would resurrect a room this stage
does not own. During a retry (`retrying: true`), the snapshot that precedes the retry's successful
`JoinAck` is legitimate, so it is accepted.

`stageJoinedSnapshot.test.ts` pins all four cases: recover a reconnect denial, keep a fresh denial
offline, recover on a later resync after dismissal, and ignore a snapshot after retries are
exhausted.

### 6.5 `useStageRoom.ts`: the wiring, and the `joinedRef` trick

The hook owns the hub client, the clock sampler, and the claim controller. Two details matter for
Slice 6:

```ts
onHubError: (error) => {
  if (!disposed && isStageAlreadyClaimedError(error)) {
    claimRetryRef.current?.denied(joinedRef.current);
    samplerRef.current?.stop();
    setRoom(createEmptyRoomState());
    setStatus('offline');
  }
},
```

`joinedRef.current` is the "was this stage ever live?" bit. A fresh page join sees `HubError` before
the failed `JoinAck`, and `joinedRef` is still `false`, so the controller classifies it as
non-retryable. A reconnect denial arrives after the stage had joined, so `joinedRef` is `true` and
the controller schedules retries.

The second detail is the empty room on denial:

```ts
setRoom(createEmptyRoomState());
setStatus('offline');
```

A denied stage must render **no room state**, not stale state from before the denial. That matches
the server contract (no snapshot, no membership) and prevents a second stage from showing a queue it
cannot act on.

`connect()` makes the same distinction for the initial join:

```ts
const outcome = classifyStageJoinAck(ack);
if (outcome === 'already-claimed') {
  if (!disposed) {
    claimRetry.denied(false);
    setRoom(createEmptyRoomState());
    setStatus('offline');
  }
  return;
}
```

`dismissClaimDenied` calls `claimRetryRef.current?.dismiss()` and clears both flags, so dismissing
also cancels a queued retry.

### 6.6 `songMedia.ts`: demo GUIDs become static assets in every mode

The zero-egress promise lives in this module. The backend seeds three demo songs with deterministic
RFC 4122 v5 GUIDs (`DemoSongIds`), while the dev fallback historically used directory slugs as ids.
The catalog exposes both. `songMedia.ts` bridges them:

```ts
const DEMO_SONG_GUIDS: Readonly<Record<string, DemoTrackSlug>> = {
  'f00101c3-7ee3-5892-b4fc-63cc5cbe9d90': 'synth-twinkle-variations',
  '6c9b8d40-cf63-5bcb-b413-94d9b19da3f2': 'synth-spoken-telegram',
  'ce5db45b-074d-5672-a724-72e23e8818d4': 'synth-countdown-canyon',
};
```

`demoSlugForSong` first tries the id directly (slug or GUID), then the catalog. If it resolves, the
source is static:

```ts
export function buildDemoTrackSource(slug: DemoTrackSlug): LibraryTrackSource {
  const base = `/demo-tracks/${slug}`;
  return {
    mediaId: slug,
    instrumentalUrl: `${base}/instrumental.opus`,
    vocalsUrl: `${base}/vocals.opus`,
    lyricsUrl: `${base}/lyrics.json`,
  };
}
```

Note that these URLs are **relative and never go through `apiUrl`**. That is the point: they resolve
against the SPA origin. In cloud that is Static Web Apps; in self-host it is the same Kestrel that
serves `wwwroot`; in dev it is the Vite origin, which also serves `public/`. One code path, three
deployments, zero media bytes on the API origin.

The catalog cache is 30 seconds (`SONG_CATALOG_TTL_MS`), with invalidate-and-retry-once on a miss.
Why cache at all? Because `resolveTrackSource` runs per playback transition, and a fresh catalog
fetch each time would add latency to a song start. Why expire? Because a library song can be added
while the room is live, and a permanent cache would resolve it to the wrong id forever. The
`catalogHasSong` + `fromCache` check is what distinguishes "this id is genuinely not a catalog row"
from "the cache predates the row".

### 6.7 `StageShell` and `RemoteApp`: the visible surfaces

`StageShell` gets three new values from `useStageRoom` and renders two pieces of UI:

```tsx
<ColdStartVeil active={roomStatus === 'connecting'} />

{claimDenied && (
  <div ... data-stage-claim-retrying={claimRetrying ? 'true' : undefined}>
    ...
    {claimRetrying && ' Retrying…'}
    <button type="button" className="remote-link" onClick={dismissClaimDenied}>
```

The notice is dismissible, says whether a retry is in progress, and never replaces the local demo
stage. A denied stage is still a usable karaoke screen; it just is not *this room's* stage.

`RemoteApp` mounts the same veil while `api.status === 'connecting'`, so a phone joining a sleeping
demo sees the same branded wait. `LibraryTab` fetches `/api/songs` through `apiUrl`, and `LobbyView`
builds the QR `<img src>` through `apiUrl`. Those three call sites are the entire cross-origin
surface for the phone.

---

## 7. Deployment deep dive

This section replaces the usual second client section. Slice 6's second half is infrastructure, and
the code is shell, bicep, YAML, and a unit file.

### 7.1 Azure: `main.bicep`

The template declares seven resources — six services plus the SQL firewall rule — and a set of
outputs. The choices that matter:

| Resource | Choice | Why it is $0 or correct |
|---|---|---|
| Log Analytics | `PerGB2018`, `dailyQuotaGb: 0.16` | 5 GB/month free grant; 0.16 × ~31 ≈ 4.96 GB, a hard stop not an alert |
| Azure SQL server | `publicNetworkAccess: Enabled`, firewall `0.0.0.0–0.0.0.0` | "Allow Azure services"; no developer IP is opened |
| Azure SQL database | `GP_S_Gen5_2`, `useFreeLimit`, `AutoPause`, 32 GiB, local backup | Free offer; exhaustion pauses instead of billing |
| Container Apps env | Log Analytics destination | One place for container logs, inside the grant |
| Container App | Consumption, `minReplicas: 0`, `maxReplicas: 1`, sticky, Single revision | Scale-to-zero + ADR-001 correctness |
| Static Web App | `Free` | Free CDN/TLS for the SPA and demo tracks |

Three wiring details are worth reading in the file:

**Sticky sessions require single-revision mode.** The bicep comments say it directly:
`activeRevisionsMode: 'Single'` and `stickySessions: { affinity: 'sticky' }` are a pair. The ARM
property is `stickySessions`; the shorthand "sessionAffinity" is not a deployable name.

**The startup probe budget is 310 s.** `initialDelaySeconds: 10` plus `failureThreshold: 10` at
`periodSeconds: 30` gives 10 + 300. That covers image pull, container boot, migrations, seeding,
rehydration, and a SQL wake. `/healthz` reports process health, not database health, by design.

**The connection string is a secret.** `configuration.secrets` holds
`karaokay-connection-string`, and the env entry uses `secretRef`:

```bicep
{
  name: 'ConnectionStrings__Karaokay'
  secretRef: 'karaokay-connection-string'
}
```

That keeps the password out of revision metadata and `az containerapp show` output. `sqlAdminPassword`
stays a `@secure()` parameter for the SQL server resource itself. This is re-audit m3.

The cloud forwarded-headers switch is also an env value, not an appsettings key:

```bicep
{
  name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
  value: 'true'
}
```

Deployment-only on purpose: the app's own `KnownProxies` path must stay dormant in cloud so the two
middlewares never double-apply.

### 7.2 `api.Dockerfile`: build once, run unprivileged

The image is a two-stage build:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/apps/Karaokay.Api/Karaokay.Api.csproj \
    --configuration Release \
    --output /publish \
    --property:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /publish ./
COPY src/clients/web/public/demo-tracks ./demo-tracks

ENV ASPNETCORE_ENVIRONMENT=cloud \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER app
```

Four decisions:

1. **The whole repo is copied** rather than hand-listing csproj files. With eleven projects and
   central package management, a missed reference would only fail at publish. `.dockerignore`
   keeps the context small.
2. **`aspnet:10.0` is Ubuntu Noble and ships ICU**, which is why ADR-013 needs no Dockerfile change
   when it flips `InvariantGlobalization` to `false` for SQL Server.
3. **Demo tracks are copied into `/app/demo-tracks`** so the startup seeder can populate the catalog.
   They are not served: `EnableMediaEndpoints=false` and `wwwroot` is excluded by `.dockerignore`.
4. **`USER app`** runs as the base image's non-root UID 1654. The app writes no durable local state;
   Azure SQL is the store.

### 7.3 The two workflows

`deploy-demo.yml` is manual (`workflow_dispatch`) because it creates real resources and consumes the
operator's secrets. The steps:

1. checkout, `azure/login@v2` with `AZURE_CREDENTIALS`;
2. `az group create` (idempotent);
3. `docker login ghcr.io` with `GITHUB_TOKEN`, build, push `sha-<short>` and `latest`;
4. `az deployment group create` with the image ref and SQL credentials, then read the outputs;
5. fetch the SWA deployment token with `az staticwebapp secrets list`;
6. Node 24, `npm ci`, `npm run build` with `VITE_API_BASE_URL=<apiUrl>`;
7. `Azure/static-web-apps-deploy@v1` with `action: upload`, `app_location: src/clients/web/dist`,
   and `skip_app_build: true`;
8. poll `${API_URL}/healthz` for up to 420 s, logging the active revision's health;
9. write a summary with both URLs and the cold-start note.

The file records two honest caveats. **GHCR packages are private by default on the first push**, so
the operator must make the package public (or set `GHCR_PAT` and wire registry credentials); the
health poll is what turns a pull failure into a red job instead of a false success. And the **420 s
poll deliberately exceeds the 310 s probe budget**: the first deploy also pulls the image and may hit
a cold SQL wake, so it is a diagnostic window, not a second SLA.

`live-smoke.yml` is a gated weekly job:

```yaml
on:
  schedule:
    - cron: '0 12 * * 1' # Mondays 12:00 UTC
  workflow_dispatch:
```

It exits green when `LIVE_DEMO_URL` is unset, so the badge is not a lie before a deployment exists.
Once set, it runs `npm run test:e2e:live` against the real site and uploads the Playwright report on
failure. The live spec has **no `webServer`** — the target is deployed, not local — and a 90 s
cold-boot budget computed from `Date.now()` for the first navigation.

### 7.4 `create-karaokay-lxc.sh`: the host-side entry point

The script runs as root on Proxmox VE and refuses otherwise:

```bash
[ "$(id -u)" -eq 0 ] || die "run this script as root on the Proxmox VE host"
command -v pct >/dev/null 2>&1 || die "pct not found; run this on a Proxmox VE host"
command -v pveam >/dev/null 2>&1 || die "pveam not found; run this on a Proxmox VE host"
```

It prompts for CTID (default 120), hostname, IP/CIDR, gateway, DNS, cores, memory, disk, storages,
bridge, public URL, NPM IP, and a root password. Defaults are deliberately ordinary
(`10.0.0.120/24`, 2 cores, 2048 MiB, 8 GiB). The template is the newest available
`debian-12-standard_*`:

```bash
default_template="$(pveam available --section system 2>/dev/null | awk '$2 ~ /^debian-12-standard_/ { print $2 }' | sort -V | tail -n 1 || true)"
```

Creation is skipped when the CTID already exists, and the container is started if needed:

```bash
if pct status "$ctid" >/dev/null 2>&1; then
  log "Container ${ctid} already exists; skipping creation"
else
  pct create "$ctid" "$template_ref" \
    --hostname "$ct_hostname" \
    --unprivileged 1 \
    ...
```

`--unprivileged 1` and `--onboot 1` are the two flags that matter: no host-root mapping and a
container that comes back after a Proxmox reboot.

The re-run fix from the review is the env forwarding. Only non-blank answers are passed:

```bash
provision_env=()
if [ -n "$public_base_url" ]; then
  provision_env+=("PUBLIC_BASE_URL=$public_base_url")
fi
if [ -n "$npm_ip" ]; then
  provision_env+=("NPM_LXC_IP=$npm_ip")
fi
if [ "${#provision_env[@]}" -gt 0 ]; then
  pct exec "$ctid" -- env "${provision_env[@]}" bash /root/provision-karaokay.sh
else
  pct exec "$ctid" -- bash /root/provision-karaokay.sh
fi
```

Why this matters: the public-URL prompt has a non-empty default, so unconditionally forwarding it on
a re-run would overwrite the value already stored in the container. A blank answer now means "keep
what is there". The NPM IP is still required on the first run (the provisioner dies without it).

### 7.5 `provision-karaokay.sh`: idempotent, ordered, and secret-aware

The provisioner runs as root *inside* the LXC. Its order is the dependency order:

1. `apt-get install` ca-certificates, curl, ffmpeg, gnupg, openssl, postgresql, python3,
   python3-venv, sudo, ufw.
2. Add Microsoft's Debian repo for the detected release and install `aspnetcore-runtime-10.0`.
3. Install Deno system-wide and **gate on 2.3.0**:
   ```bash
   if ! dpkg --compare-versions "$deno_version" ge "2.3.0"; then
     die "Deno 2.3+ is required but ${deno_version} was installed"
   fi
   ```
4. Create the `karaokay` system user (no login shell) and `/opt/karaokay/{app,media/library,ytdlp-cache,yt-dlp}`.
5. Create the yt-dlp venv **as `karaokay`**, never `pip` as root:
   ```bash
   sudo -u karaokay python3 -m venv /opt/karaokay/yt-dlp
   sudo -u karaokay /opt/karaokay/yt-dlp/bin/pip install --upgrade --quiet yt-dlp
   ```
6. Require PostgreSQL 15+, force `listen_addresses = 'localhost'`, restart it.
7. Read or generate the password once:
   ```bash
   if [ -n "$stored_password" ]; then
     db_password="$stored_password"
   else
     db_password="$(openssl rand -hex 24)"
   fi
   ```
8. Write `/etc/karaokay/karaokay.env` (0640 root:karaokay) with exactly the keys in §5.3.
9. `CREATE ROLE`/`ALTER ROLE` and `CREATE DATABASE`/`ALTER DATABASE OWNER`, then a real `psql`
   smoke query over TCP.
10. Configure ufw: default deny incoming, allow outgoing, allow 5255/tcp **only** from the NPM IP
    (plus the optional Proxmox host rule).
11. Write the unit from a quoted heredoc between the `# karaokay-api.service begin/end` sentinels,
    run `systemd-analyze verify`, install it, `daemon-reload`, and **enable but do not start**.

Step 11's "enable, not start" is deliberate: the app is not deployed yet, so starting it would
crash-loop on a missing `Karaokay.Api.dll`. `deploy-selfhost.sh` is the thing that starts it.

The password rules are the M6 half. The provisioner generates a 48-hex-character password, stores it
only in the 0640 env file, and reuses it on every re-run. It never appears in the repository, and
`AppHostConfigurationTests.PostgresPasswordParameterHasNoCommittedLiteral` scans the AppHost source
to keep the development literal from coming back.

### 7.6 The unit: hardened by default

The unit is short enough to read whole, and the hardening is the point:

```ini
[Service]
User=karaokay
Group=karaokay
WorkingDirectory=/opt/karaokay/app
EnvironmentFile=/etc/karaokay/karaokay.env
ExecStart=/usr/bin/dotnet /opt/karaokay/app/Karaokay.Api.dll
Restart=always
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=/opt/karaokay/media /opt/karaokay/ytdlp-cache
```

The directives themselves are defined in §2.5; the one pairing worth restating is that
`ProtectSystem=strict` is why `ReadWritePaths` is not optional — without it the API could not write
the media library or the yt-dlp cache. `ProtectHome=true` hides `/home`, `/root`, and `/run/user`; the
service user has a home at `/var/lib/karaokay` but the app does not need it in production.

The provisioner's heredoc is byte-identical to `scripts/proxmox/karaokay-api.service`, and
`SelfHostingScriptsTests.ProvisionerEmbedsTheStandaloneUnitVerbatim` compares the block between the
sentinels. Without that test, the reviewed file and the executed copy could drift silently.

The review's N-c lists hardening still owed: `PrivateDevices`, `RestrictAddressFamilies`,
`SystemCallFilter`, `MemoryMax`, and redirecting `DENO_DIR` into a writable path for yt-dlp's Deno
challenge. These are improvements, not regressions.

### 7.7 `deploy-selfhost.sh`: publish, build, sync, restart, prove

The deploy script runs from a workstation and takes one argument, `root@<lxc-ip>`. It checks for
`dotnet`, `npm`, `rsync`, and `ssh`, then:

```bash
dotnet publish "${repo_root}/src/apps/Karaokay.Api" -c Release -o "${work_dir}/api"
npm --prefix "${repo_root}/src/clients/web" ci
npm --prefix "${repo_root}/src/clients/web" run build
```

The rsync split is the ownership boundary:

```bash
rsync -az "${work_dir}/api/" "${target}:/opt/karaokay/app/"
rsync -az --delete "${repo_root}/src/clients/web/dist/" "${target}:/opt/karaokay/app/wwwroot/"
```

The app root has **no `--delete`**: it also contains `wwwroot` (synced separately) and possibly
operator files. `wwwroot` **does** use `--delete`, because the SPA build owns it entirely and stale
hashed assets should not accumulate.

Then ownership, restart, and health:

```bash
ssh "$target" "chown -R karaokay:karaokay /opt/karaokay/app"
ssh "$target" "systemctl restart karaokay-api"
```

The health loop polls `http://127.0.0.1:5255/healthz` **from inside the container** for 120 s, then
dumps the last 50 journal lines on failure. Polling the public URL would conflate app health with
NPM/DNS/certificate state; this script proves the app, and the manual checklist proves the edge.

There is no rollback (N-f). The previous publish directory is overwritten and `Restart=always` keeps
the new build running. A failed health check gives you the journal, not a revert.

### 7.8 `dev:lan`: testing a real phone before deploying

The last deployment story is the smallest and the most useful day to day. `package.json` adds:

```json
"dev:lan": "vite --host 0.0.0.0"
```

Plain `npm run dev` stays loopback-bound. `dev:lan` binds all interfaces so a phone on the same LAN
can reach `http://<dev-machine-LAN-IP>:5173/stage`.

`vite.config.ts` then flips the proxy:

```ts
const apiProxy = {
  '/api': { target: 'http://127.0.0.1:5255', changeOrigin: false },
  '/hubs': { target: 'http://127.0.0.1:5255', changeOrigin: false, ws: true },
};
```

With `changeOrigin: false`, the API receives the browser's `Host` (`192.168.x.y:5173`), so
`BuildJoinUrl`'s fallback produces `http://192.168.x.y:5173/remote?code=…` — an address the phone can
open. The phone's API and WebSocket traffic still goes through the Vite proxy, so the API remains
loopback-bound and CORS remains loopback-only. `PublicBaseUrl` still wins when set.

Caveats are documented in [`../self-hosting.md` §14](../self-hosting.md#14-for-developers-testing-from-a-real-phone):
DHCP can change the LAN IP, the OS firewall may block Node, and `dev:lan` is for a trusted home LAN —
never port-forward it. A LAN hostname instead of a raw IP needs `server.allowedHosts`.

The [Slice 3 walkthrough](slice-3-walkthrough.md) carries an additive 2026-11-30 note recording that
this replaced its earlier workaround (a manually configured `PublicBaseUrl` pointing at the dev
machine).

---

## 8. Architecture decisions, with consequences

Four ADRs carry Slice 6. Each is summarized here as context → options → choice → consequences; the
ADR itself has the full alternatives table.

### 8.1 ADR-012 — cloud persistence, zero egress, and the Azure shape

**Context.** The app was provider-shaped in intent but not configuration. Persistence had only the
Npgsql history; Azure SQL needs SQL Server. The cloud database pauses, so the first query can fail
transiently for a minute. Serving stems through a scale-to-zero container would add egress and a
second cold layer per song. The SPA assumed same-origin `/api` and `/hubs`. Nothing deployed the
stack, and two blueprint filenames did not match what the platform reads.

**Options.**

- Two migration folders in one assembly versus a separate migrations project;
- EF's default retry budget versus a tuned one;
- graceful database-less cloud mode versus fail-fast;
- API-served media versus static demo assets;
- SWA reverse-proxying `/api`/`/hubs` versus direct Container App ingress;
- deployment policy: a committed live URL and deploy-on-push, versus a marked placeholder, manual
  dispatch, and a gated weekly smoke.

**Choice.** `Database:Provider` selects Npgsql or SQL Server, with SQL Server migrations in
`Karaokay.Migrations.SqlServer` because EF filters by context type, not folder; an unknown provider
fails startup when a connection string exists. `SqlServerResilience` sets 9 retries × 10 s ⇒ a 61 s
minimum window, just past the 60 s wake. `ASPNETCORE_ENVIRONMENT=cloud` loads the cloud profile and
**fails fast** without `ConnectionStrings:Karaokay`. `Features:EnableMediaEndpoints=false` makes all
four media routes 404 while the catalog and hub keep working; the SPA resolves three demo GUIDs to
static `/demo-tracks/<slug>/…`. ACA's `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` supplies
rightmost-entry client IPs, while the app's explicit `KnownProxies` block stays dormant. The SPA calls
the Container App directly via optional `VITE_API_BASE_URL`, with CORS credentials from the SWA
origin and `PublicBaseUrl` pointing at the web origin. GHCR is public after the first push. The SWA
config file is `public/staticwebapp.config.json`. Deployment is manual with a weekly gated smoke.

**Consequences.** One codebase still runs both modes; the demo's bandwidth and cold-start cost are
bounded by JSON + SignalR; direct ingress keeps ADR-001 intact. The price is two migration sets to
maintain, a SQL Server matrix that only runs in CI, a deliberately less capable cloud profile, a
cold boot that can still exceed 90 s on an unlucky wake, a long-lived service-principal secret, and a
publicly pullable image with no secrets in it.

### 8.2 ADR-011 — one stage per room and idle-room reclamation

**Context.** Slice 3's review left M2 (the stage role was client-declared, so any guest could join as
`"stage"` and invoke stage-only methods) and M3 (rooms were never closed, and the four-letter space
is only 279,841 codes). On a private LAN those were pranks and leaks; on a public URL they are
unauthenticated writes and a denial-of-service surface. The demo has no accounts and no out-of-band
channel, so any fix had to work with a room code and a SignalR connection — and survive a transport
reconnect that replaces the connection id.

**Options.**

- A stage secret in the URL/QR (leaks to every phone);
- binding the claim to the session token (rotates on every join);
- trusting the first stage forever (a closed laptop locks the room), or a server-side grace window
  keyed on IP/user agent (no stable identity to match);
- giving the denied stage a read-only snapshot (membership-grade disclosure);
- sweeping on every join (hot-path full scan);
- capping total rooms (slow leak → instant outage);
- deleting closed rooms (loses history, needs cascades).

**Choice.** Exactly one live stage per room, claimed by **connection id** under the room's
`CommandLock`; disconnect frees it; a rehydrated room starts unclaimed. Denial is total: failed
`JoinAck(..., "StageAlreadyClaimed")` plus `HubError(StageAlreadyClaimed)`, with no snapshot, no
membership, and no group subscription; later commands fail `NotJoined`. Identity changes remove the
old participant, leave the group, and emit `ParticipantLeft`. The web stage retries only a
reconnect/resync denial, twice, ~30 s apart, with a dismissible notice; a fresh join never retries.
`RoomGarbageCollector` sweeps every 60 s and closes participant-less rooms after 120 min (ever
joined) or 30 min (never joined), persisting `ClosedAtUtc` before eviction, fail-open on persistence
errors. A filtered unique index on open codes makes the space reusable. `POST /api/rooms` is limited
to 6 per 10 minutes per IP, disableable for Playwright.

**Consequences.** A visitor cannot seize stage authority by claiming a role; a denied connection has
zero standing; idle traffic stops consuming codes; the claim and collector add no new lock order.
Accepted: a reconnect collision can be visible for up to ~60 s; a hostile guest can still occupy the
claim *first*; closed rooms are retained as history; the limit is per IP, not per person; and the
collector's persistence-failure branch is the least-exercised path.

### 8.3 ADR-013 — invariant globalization, with two exceptions

**Context.** Slice 1 set `<InvariantGlobalization>true</InvariantGlobalization>` repo-wide so golden
fixtures compare byte-for-byte on every machine. Slice 6a added the first `Microsoft.Data.SqlClient`
path, and SqlClient does not degrade under invariant mode: `SqlConnection.TryOpen` throws
`NotSupportedException` before any network I/O because it needs culture data for collation and type
conversion. CI saw eleven SQL Server failures at connect time; the Docker-less dev machine saw none,
because those tests skip there.

**Options.**

- Turn invariant mode off repo-wide (discards fixture determinism, grows every image);
- keep it and skip the SQL tests (leaves the deployed demo broken);
- add ICU and keep the property (the check is keyed to the runtimeconfig, not ICU presence);
- set culture at runtime (cannot satisfy a hard `NotSupportedException`);
- a `Directory.Build.props` condition on `PackageReference` (props evaluate before packages are
  known; hides the requirement);
- override only the test project (the testhost has its own runtimeconfig).

**Choice.** Keep `true` as the default. Set `false` only in `Karaokay.Api.csproj` and
`Karaokay.IntegrationTests.csproj`, each with a one-line comment pointing at the ADR.
`Karaokay.Migrations.SqlServer` needs nothing (class library, no runtimeconfig, opens no connection).
No Dockerfile change: `aspnet:10.0` is Ubuntu Noble and ships ICU.

**Consequences.** SqlClient works in the API, the testhost, and the Azure container; the deterministic
projects stay invariant; the change is two project properties. The cost is a slightly larger startup
footprint for the two hosts, a rule every future SqlClient project must repeat, and two files that
intentionally diverge from `Directory.Build.props` — which is why the ADR and the project comments
exist.

### 8.4 ADR-009 — bare-metal systemd in one LXC behind NPM

**Context.** The operator already runs Proxmox VE, an NPM LXC with Let's Encrypt/DuckDNS, and wants
the real product at home for $0. The questions were narrow: runtime (Compose, Aspire publish, or
bare metal), TLS (Kestrel or NPM), serving shape (separate web host or one origin), and proxy
awareness (how the QR stays correct when Kestrel sees a private host).

**Options.**

- Docker Compose inside the LXC (kept as a documented secondary path, unbuilt);
- Aspire publish as the installer (dev orchestration, not a host installer);
- Kestrel terminating TLS (duplicates NPM's certificates, WebSockets, and port 443);
- a separate web host and API origin (reintroduces CORS and a second upstream);
- multiple replicas behind NPM (needs a backplane; violates ADR-001).

**Choice.** One unprivileged Debian LXC, bare-metal `karaokay-api.service` as the `karaokay` user,
Kestrel on plain `http://0.0.0.0:5255`, NPM terminating TLS with websockets ON. The API serves the
built SPA from `wwwroot` with a fallback, so NPM has one upstream and stage/remote/REST/SignalR are
same-origin. `UseForwardedHeaders` trusts `X-Forwarded-For/-Proto/-Host` **only from the NPM LXC IP**
after clearing both default trust lists; `PublicBaseUrl` stays the explicit QR override; CORS stays
an explicit allow-list. PostgreSQL is loopback-only with a generated password. ufw allows 5255 only
from NPM.

**Consequences.** Reuses the operator's existing proxy, certificates, and DNS; no production CORS;
small and debuggable; full self-host feature set; single-instance correctness by construction. The
accepted risks are that DuckDNS and NPM are assumptions, not repo-controlled; the NPM IP must be
stable; forwarded headers must stay locked down; one LXC is a single point of failure; and `yt-dlp`
and Deno drift and need periodic updates. The Docker Compose path is not removed, only deprioritized.

### 8.5 The two spec→delivery reconciliations

Both are recorded because the blueprint text and the shipped code disagree, and the code is right:

1. **The SPA fallback.** The spec said `MapFallbackToFile("index.html")`. The delivery is a custom
   `MapFallback` delegate with segment-aware `/api`/`/hubs` exclusions, GET/HEAD only, and the
   framework's `{*path:nonfile}` behavior for dotted paths. ADR-009 describes the fallback without
   naming the helper, and the blueprint's version-1.6 note records the change; §7's Slice 6b file
   bullet still says `MapFallbackToFile("index.html")`.
2. **`ClearForwardedHeaders()` does not exist on .NET 10.** The delivery clears `KnownIPNetworks`
   and `KnownProxies` (with `KnownNetworks` obsolete on net10). The stale wording was fixed in
   ADR-009 and ARCHITECTURE §7 alongside the same re-audit.

---

## 9. Testing the slice

### 9.1 Unit tests

All three live in `src/tests/Karaokay.UnitTests/`.

| File | What it pins |
|---|---|
| `RoomGarbageCollectorTests.cs` | Never-joined uses the 30 min budget; joined uses 120; a live participant always blocks closure; close persists `ClosedAtUtc` before eviction and a second sweep is a no-op |
| `StageHubJoinTests.cs` | Seven facts: denial shape, no membership, and `NotJoined` on later commands; former guest detached; `UpsertParticipant` cannot steal the claim; denial leaves state untouched; disconnect frees the claim; same-stage rejoin idempotent; same-identity guest rejoin quiet |
| `SqlServerResilienceTests.cs` | The 61 s window covers the wake; the helper follows EF's exponential shape; a theory checks the formula at other counts/caps |

### 9.2 Integration tests (local vs Docker-gated)

All live in `src/tests/Karaokay.IntegrationTests/`; the lane column is what runs where.

| File | Lane | What it pins |
|---|---|---|
| `HostStartupValidationTests.cs` | local | Cloud without a connection string fails fast; unknown provider with a connection string fails; `DatabaseProviders.IsKnown` accepts unset/`postgres`/`sqlserver` and rejects the rest |
| `CloudForwardedHeadersIntegrationTests.cs` | local | ACA flag partitions on the rightmost `X-Forwarded-For`; spoofed left entries cannot choose a bucket; the header is ignored without the flag |
| `SelfHostingIntegrationTests.cs` | local | Public-origin preflight only; `wwwroot` bundle served with fallback; `/api`/`/hubs` 404; `/apifoo`/`/hubsX` serve the shell; POST → 405; `/foo.bar` → 404 |
| `QrJoinUrlTests.cs` | local | Absolute URL theory; trusted headers produce the public join URL; `PublicBaseUrl` wins; untrusted headers ignored |
| `SelfHostingScriptsTests.cs` | local | The provisioner's heredoc is byte-identical to the standalone unit |
| `AppHostConfigurationTests.cs` | mixed | No committed password literal (source scan); isolated volume selection; Docker-gated boot with the supplied password |
| `CloudIsolationIntegrationTests.cs` | Docker | Catalog seeds, four media routes 404, YouTube REST + hub disabled, room flow works on SQL Server |
| `ProviderMatrixTestsBase.cs` (+ Postgres/SqlServer) | Docker | Same five facts on both providers: migrations/history, deterministic catalog, room flow, both filtered indexes |
| `SqlServerRetryIntegrationTests.cs` | Docker | Injected 40613/40197: two failures then success; count still completes; elapsed < 61 s |
| `RoomLifecycleIntegrationTests.cs` | Docker | Close → evict → persist → code reuse |
| `RoomRateLimitIntegrationTests.cs` | Docker | 429 + `Retry-After` + ProblemDetails body |

The split matters. A local green run proves the non-container half; the 48 skips are the provider
matrix, cloud isolation, lifecycle, rate-limit, retry simulation, and the Aspire boot. CI is the
authority for SQL Server, and ADR-012 says so plainly.

### 9.3 Vitest

All live under `src/clients/web/src/` — `coldStart.test.ts` in `lib/`, `apiBaseUrl.test.ts` in
`lib/api/`, and the other three in `features/stage/`.

| File | What it pins |
|---|---|
| `coldStart.test.ts` | Starts on `waking-stage`, swaps after 4 s, settles/cancels cleanly, restart resets the boundary, both labels |
| `apiBaseUrl.test.ts` | Empty ⇒ same-origin; absolute join without double slashes; path prefix preserved; non-http(s) warns and falls back; relative path rejected |
| `songMedia.test.ts` | Catalog id bridging, demo GUID → static assets in both modes and with the catalog offline, 30 s cache, invalidate-and-retry-once |
| `stageClaim.test.ts` | Fresh denial never retries; resync retries at 30 s; two failures keep the notice; dismiss cancels; in-flight result ignored after dismissal; duplicate error tolerated |
| `stageJoinedSnapshot.test.ts` | Reconnect denial recovers; fresh denial stays offline; later resync recovers after dismissal; exhausted retries ignore snapshots |

### 9.4 Playwright and static checks

- **Default lane, `playwright.config.ts`** — ignores `live-demo-smoke.spec.ts`, boots fallback mode
  with `MediaRoot=public/demo-tracks` and `RoomRateLimit__PermitLimit=0`, and runs **16/16**.
- **`selfhost-production.spec.ts`** — three serial tests against a real production bundle in a temp
  content root: `/stage` serves the shell; the QR decodes to
  `${PublicBaseUrl}/remote?code=…`; a second context joins and queues "Twinkle Variations" while the
  stage observes it over SignalR. DB-less (`ConnectionStrings__Karaokay=''`) and on an ephemeral
  port, with process-group cleanup.
- **`live-demo-smoke.spec.ts`** — the 90 s cold-boot, join/queue/play, canvas-pixel, and zero-egress
  probe (`expect(apiMediaRequests).toEqual([])`). Gated on `LIVE_DEMO_URL`.
- **Static** — `shellcheck` + `bash -n` on all three scripts (CI step added), and
  `systemd-analyze verify` on the unit copy.

---

## 10. Frequently confusing points

**"Is Slice 6a deployed?"** No. It is deploy-ready: bicep, image, workflows, and tests exist, and the
operator has not run them. The README URL is a placeholder, and `live-smoke.yml` is a green no-op
until `LIVE_DEMO_URL` exists. Do not read "COMPLETE" as "live".

**"Why does the API sometimes take a minute to answer, and why is that not a failure?"** Two cold
layers: the Container App scales from zero (5–30 s), and Azure SQL auto-pauses (30–60 s). The retry
budget absorbs the SQL wake; the client shows "waking the stage…" then "Waking database…". An idle
demo wakes into a loading experience, never an error. The budget is **9 retries capped at 10 s**:
what must exceed 60 s is the *minimum cumulative* window (61 s), not the retry count — once the
exponential reaches the cap, the cap does the work.

**"Why not put SQL Server migrations in a subfolder of Infrastructure?"** EF Core discovers
migrations by the context type recorded inside each migration, not by folder. Two sets for one
`KaraokayDbContext` in one assembly produce one colliding history. The separate assembly is the
supported isolation.

**"Why is `InvariantGlobalization` still true if SQL Server needs it false?"** Because most projects
never open SqlClient and depend on invariant formatting for byte-exact fixtures. Only the API process
and the integration testhost open SqlClient, so only they override it. `Karaokay.Migrations.SqlServer`
is a class library with no runtimeconfig.

**"Why does the second stage get no snapshot at all? Wouldn't read-only be friendlier?"** A snapshot
is membership-grade disclosure and would let the second stage render room state it cannot act on.
More importantly, clients would treat denial as a soft state and retry commands. Total denial is
testable with one join plus one follow-up command, and it matches the security story.

**"Why does a reconnect denial retry but a fresh denial not?"** A reconnect gets a *new connection
id* while the server may still see the old one as the live stage for ~30 s, so the stage is colliding
with itself. A fresh join is colliding with someone else. Retrying the first is recovery; retrying
the second is rude and futile.

**"Why does the QR encode a different host in each environment?"** Because `BuildJoinUrl` follows a
precedence: an explicit `PublicBaseUrl` wins; otherwise the request's scheme and host are used. Those
come from forwarded headers behind NPM (or ACA's switch) in production, and from the browser's own
`Host` through the Vite proxy in dev. That is why self-host configures both, cloud sets only
`PublicBaseUrl` and relies on ACA's header switch, and `dev:lan` needs `changeOrigin: false` so the
API sees `192.168.x.y:5173` rather than `127.0.0.1:5255`.

**"Why does cloud set both `Cors__AllowedOrigins__0` and `__1`?"** Configuration arrays merge by
index. Index 0 and 1 replace the two loopback origins in `appsettings.cloud.json`; setting only one
leaves the other. Both are set to the SWA origin, so the production list is SWA-only (with a harmless
duplicate).

**"Why is the image public in GHCR?"** So the Container App can pull it without a long-lived registry
secret. The image contains no secrets — the connection string is an environment secret at runtime.
The private+PAT path is documented for operators who disagree.

**"Why did the re-audit matter if both reviews said SHIP?"** Because two claims were not backed by
tests (cloud fail-fast and unknown-provider), and one major was real: the room limiter partitioned on
the ACA ingress IP, so every public visitor shared one 6/10-minute bucket. `0c66abf` added the tests,
the forwarded-headers switch, the secretRef, the `.dockerignore` rule, the volume seam, and the
snapshot restore path.

---

## 11. Where this leaves the project

**Slice 7 is next: the Android C++ Oboe audio engine.** The browser stage is the only ground truth
today; Slice 7 adds `native/karaoke-audio` (Oboe streams, an SPSC ring, a decoder), a P/Invoke
bridge, and drift telemetry, followed by Slice 8's SkiaSharp renderer and dual-mode Android UI. The
web client stays the reference implementation, and Slice 6's deployment stories do not change: the
API contract, room model, and claim semantics are platform-independent.

**The re-audit backlog is recorded, not fixed.** [`../PROJECT_STATE.md` §2.10](../PROJECT_STATE.md)
lists N-a…N-i:

- **N-a** — the lifecycle integration assertion scans the whole registry; it becomes order-dependent
  with a second test in the fixture.
- **N-b** — `useStageRoom`'s retry and `StageClient.resync` can issue duplicate `JoinRoom` invokes.
  Harmless (the hub is idempotent) but noisy.
- **N-c** — more systemd hardening: `PrivateDevices`, `RestrictAddressFamilies`, `SystemCallFilter`,
  `MemoryMax`, and a writable `DENO_DIR`.
- **N-d** — the root password on `pct create`'s argv and the DB password in `psql` argv; local and
  short-lived.
- **N-e** — the bare `debian-12-standard` fallback produces a poor downstream error; fail with a
  `pveam update` hint.
- **N-f** — no deploy rollback; the previous publish directory is gone on failure.
- **N-g** — `npx --prefix … playwright test` from the repo root runs Vitest files; use
  `npm --prefix src/clients/web run test:e2e`.
- **N-h** — `PostgresApiFixture` is per-class while SQL Server uses a collection fixture.
- **N-i** — three design-time connection-string literals now exist; consolidate them.

**The manual checklist is still the operator's.** Clean-host LXC creation, provisioner idempotency on
a second run, NPM/Let's Encrypt/websocket configuration, LAN and cellular join-sing, `dev:lan` from a
real phone, and `pg_dump`/media restore are all in
[`../self-hosting.md` §11](../self-hosting.md#11-acceptance-checklist). No repository test simulates
them, and none should pretend to.

**A good next afternoon.** Run `dotnet build` and `dotnet test`; note the 48 skips and read one of
them (`SqlServerRetryIntegrationTests`) to see what CI owns. Then `npm ci && npm test` in
`src/clients/web`, start the API, and run `npm run dev:lan`. Open `/stage` on the dev machine, scan
the QR with a phone on the same LAN, queue "Twinkle Variations", and watch the stage play. That single
loop exercises the SPA gate, `apiUrl`, the hub, the queue, playback, and the LAN QR path. Then read
`Program.cs` top to bottom with this document open — it is 256 lines and now contains both deployment
modes in one file. If you want a second loop, set `VITE_API_BASE_URL` to a second local origin and
watch CORS and SignalR negotiate cross-origin, which is the cloud shape without the cloud bill.
