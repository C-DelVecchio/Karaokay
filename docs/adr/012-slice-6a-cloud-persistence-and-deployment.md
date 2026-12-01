# ADR-012: Cloud persistence, zero-egress media, and the Slice 6a deployment shape

- **Status:** Accepted
- **Date:** 2026-11-28
- **Deciders:** Architect
- **Context level:** Slice 6a implementation / cloud runtime and deployment
- **Related:** [ADR-001](001-single-replica-signalr-azure.md) (single replica, scale-to-zero, sticky sessions), [ADR-004](004-dual-source-media-pipeline.md) (cloud ingestion isolation), [ADR-011](011-stage-claim-and-room-lifecycle.md) (public-demo hardening), [ARCHITECTURE.md §1.2](../ARCHITECTURE.md#12-hard-constraints) (C1/C3), [ARCHITECTURE.md §5.2](../ARCHITECTURE.md#52-reconnection-handling) (two-layer cold start), [ARCHITECTURE.md §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) (Slice 6a), [slice-6a review](../review/slice-6a-review.md)

## Context

Slice 6a is the public portfolio demo: one URL a recruiter can open, with no install, for
**$0/month, permanently** (C1). The application was already provider-shaped in intent but not in
configuration:

- Persistence had only the Npgsql migration set. Azure SQL needs the SQL Server provider, and the
  two providers cannot share a migrations assembly.
- The database is a paid-tier model (serverless General Purpose) that pauses after idle; the first
  query after a pause fails with transient `40613`/`40197` errors for up to a minute.
- Media endpoints existed and served stems through the API. On Azure that would mean audio bytes
  through a scale-to-zero container, a bandwidth/egress risk and a second cold-start layer for
  every song.
- The web client assumed same-origin `/api` and `/hubs` behind the Vite proxy. Azure hosts the SPA
  (Static Web Apps) and the API (Container Apps) on different origins.
- Nothing deployed the stack, and several blueprint filenames (`swa.config.staticwebapp`,
  `containerapp.tmpl.yaml`) did not match what the platform actually consumes.

The decisions below turn the blueprint's required behaviour into one working deployment without
relaxing the $0 constraint or the single-replica SignalR correctness argument.

## Decision

### 1. `Database:Provider` selects the EF Core provider; SQL Server migrations live in their own assembly

`DatabaseProviders` maps an unset/`postgres` value to Npgsql and `sqlserver` to
`Microsoft.EntityFrameworkCore.SqlServer`. The cloud profile sets `Database:Provider=sqlserver`;
self-host and development keep the unset PostgreSQL default, so existing machines and the Aspire
AppHost need no change.

The SQL Server migrations are **not** a second folder in `Karaokay.Infrastructure`. EF Core
discovers migrations by the context type stored in each migration, and two migration sets for
`KaraokayDbContext` in one assembly collide: `MigrateAsync` would see both histories against one
database. `Karaokay.Migrations.SqlServer` is therefore a separate project referenced by the API
project for runtime use and by `dotnet ef` for scaffolding. The model itself (including the
provider-specific filtered-index syntax) remains the single `KaraokayDbContext`.

A typo in `Database:Provider` fails startup when a connection string is configured, rather than
silently falling back to PostgreSQL and producing a confusing driver error.

### 2. Tune `EnableRetryOnFailure` to outlast the auto-pause wake window

`SqlServerResilience` sets **9 retries** with a **10 s per-retry cap**. EF Core's documented
backoff is `min((2^n − 1) × (1 + rand(0, 0.1)) s, cap)`; with the random factor at its lower bound
the cumulative window is **61 s**, just past the documented 60 s upper bound of the SQL free-tier
wake. `MinimumCumulativeRetryWindow()` is unit-tested so a future "simplification" cannot quietly
drop below the budget. The transient-error set is EF Core's default, which already includes
`40613` and `40197`; no custom error list is needed.

The client still shows **"Waking database…"** during a long first request. Retries make the wake
invisible to the caller; they do not make it fast.

### 3. The cloud profile fails fast without a connection string

`ASPNETCORE_ENVIRONMENT=cloud` loads `appsettings.cloud.json` (`sqlserver`, `MediaRoot=demo-tracks`,
YouTube and media endpoints off). `Program.cs` refuses to boot in that environment when
`ConnectionStrings:Karaokay` is empty. A missing deployment variable is a loud, actionable startup
failure rather than a database-less demo that silently loses rooms, and the Container App's startup
probe keeps traffic off the replica until the process is actually listening.

### 4. Zero media egress: disable API media routes and resolve demo songs as static assets

The cloud profile sets `Features:EnableMediaEndpoints=false`. All four song media routes
(`instrumental`, `vocals`, `lyrics`, `video`) return a structured `404`; the catalog and hub still
work. The web client resolves the three bundled demo-song GUIDs to
`/demo-tracks/<slug>/{instrumental.opus,vocals.opus,lyrics.json}` on the Static Web App origin,
using the same GUID→slug map in every catalog mode. Room playback therefore reads audio and lyrics
from the static host, while the API carries only JSON, SignalR, and QR images.

This is **provable**, not aspirational:

- `CloudIsolationIntegrationTests` boots the real host in the cloud profile and asserts the four
  media routes 404 and YouTube ingestion is disabled.
- `live-demo-smoke.spec.ts` records every request whose pathname is under `/demo-tracks/` and every
  request matching `/api/songs/{id}/(instrumental|vocals|lyrics)`. It requires the former (including
  `instrumental.opus` and `lyrics.json`) and asserts the latter is empty while a room is playing.

The demo tracks are still copied into the API image at `/app/demo-tracks` because the startup
seeder reads that folder to populate the `Songs` table; that is an in-container seed source, not a
served route. The root `.dockerignore` also excludes `src/apps/Karaokay.Api/wwwroot/` — the local
production-test staging area — so a dirty workstation cannot inject song bytes into the cloud
image.

### 4a. Cloud client-IP trust uses ACA's forwarded-headers switch, not an explicit proxy list

The self-host profile trusts `X-Forwarded-*` only from the operator's NPM LXC: `Program.cs` clears
the default trust lists and adds the configured `ForwardedHeaders:KnownProxies` IPs (ADR-009). The
cloud deployment has no stable ingress IP to list, so `infra/azure/main.bicep` instead sets
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, Microsoft's documented Container Apps pattern.

That hosting-level middleware clears `KnownProxies`/`KnownNetworks` and keeps the default
`ForwardLimit=1`, so it consumes only the **rightmost** `X-Forwarded-For` entry. ACA ingress is the
only path to the container and appends the true client IP, so a client-supplied spoofed prefix
cannot choose the per-IP room-creation bucket. The app's own custom middleware stays dormant in
cloud because `ForwardedHeaders:KnownProxies` is unset there, so the two never double-apply. The
switch is deliberately deployment-only (not in `appsettings.cloud.json`), and
`CloudForwardedHeadersIntegrationTests` pins both halves: rightmost-entry partitioning with the
flag, and `X-Forwarded-For` ignored without it.

### 5. The SPA calls the Container App origin directly; no SWA reverse proxy

`VITE_API_BASE_URL` is an optional absolute API origin. When set, every API fetch and the SignalR
`/hubs/stage` connection use it; when unset, the helpers return the same relative paths as before,
so `npm run dev`, `vite preview`, the Playwright lane, and self-hosting are byte-identical to their
previous behavior. The SPA is built during deployment with the Container App URL, and the API's
CORS policy allows the Static Web App origin with credentials enabled
(`Cors__AllowedOrigins__0` and `__1`, `AllowCredentials`). Configuration arrays merge by index,
so both slots are set to the SWA origin and the deployment overrides the `localhost`/`127.0.0.1`
entries that `appsettings.cloud.json` carries; the production allow-list is SWA-only (the duplicate
origin is harmless).

Rejected: configuring Static Web Apps to reverse-proxy `/api` and `/hubs` to the Container App.
SWA's proxy layer is not a WebSocket-safe substitute for direct SignalR ingress, and a second hop
would add latency, another cold-start surface, and a configuration that is harder to reproduce
locally. Direct origin + CORS keeps one WebSocket path and uses the ACA ingress that ADR-001 chose
for sticky sessions.

`PublicBaseUrl` points at the **web** origin, not the API, so QR join URLs always encode the URL a
phone can actually open (`https://<swa>/remote?code=…`).

### 6. The image is made public in GHCR; the Container App pulls anonymously

The deploy workflow pushes `ghcr.io/<owner>/<repo>/api` tagged `sha-<short>` and `latest` with the
built-in `GITHUB_TOKEN`. The **first** run publishes the GHCR package as **private** by default
(packages inherit visibility only when the repository itself is public), so the operator must make
it public (GitHub → Packages → the package → Package settings → Change visibility → Public) before
the Container App can pull it anonymously; the post-deploy health check fails the job until it can.
A private package is a documented alternative: add a `GHCR_PAT` secret, configure
`configuration.registries`/`secrets` in the bicep, and give the Container App a pull credential.
The default, once made public, keeps the deployment free of long-lived registry secrets.

### 7. `staticwebapp.config.json` is the filename; the blueprint's `swa.config.staticwebapp` was wrong

Static Web Apps consumes exactly **`staticwebapp.config.json`**, at the root of the deployed app.
`swa.config.staticwebapp` was a planning name that the platform does not read, so no cache headers,
SPA fallback, or MIME mapping would ever have applied. The file now lives at
`src/clients/web/public/staticwebapp.config.json`; Vite copies `public/` into `dist/`, and the
prebuilt deploy action uploads `dist/` with `skip_app_build: true`. `docs/ARCHITECTURE.md` §3/§7
records the correction.

The config is intentionally small: immutable day-long caching for `/demo-tracks/*` and `/assets/*`,
an SPA navigation fallback to `/index.html` excluding `/api/*` and `/hubs/*`, and
`.opus → audio/ogg` because Static Web Apps does not know that extension. Without the MIME entry,
browsers would refuse the stems.

### 8. Deploy-ready, not deployed: a manual workflow and a gated weekly smoke

The infrastructure is `infra/azure/main.bicep` (Log Analytics, Azure SQL free offer, Container Apps
environment and app, Static Web Apps Free) plus `infra/azure/api.Dockerfile` and a root
`.dockerignore`. The deploy workflow runs on `workflow_dispatch` only: it creates real resources
and needs the operator's service-principal and SQL secrets, so an accidental push must not trigger
it. A comment documents how to add push-to-main later.

The live URL is therefore **not** in the repository yet. The README carries a clearly marked
placeholder, and `live-smoke.yml` is a no-op that exits green until the operator sets the
`LIVE_DEMO_URL` secret. Once set, the weekly job (Mondays 12:00 UTC) runs `test:e2e:live` against
the real SWA + cross-origin API:

- **No `webServer`**: the target is the deployed site, not a local build.
- **90 s cold-boot budget** for the first navigation, covering SWA delivery + Container App
  scale-from-zero + SQL auto-pause wake; later steps get generous per-action timeouts.
- The spec joins with a phone, enqueues the first library song, starts playback, asserts
  `data-phase="playing"`, checks lyric pixels on the canvas, and enforces the zero-egress probe.

A cold boot that exceeds the budget fails the job, which is the signal that the wake path or the
health probes regressed.

### 9. Bicep/runtime choices that matter for $0 and for probes

- Container Apps ingress uses `stickySessions: { affinity: 'sticky' }` (the ARM property; the
  shorthand "sessionAffinity" is not a deployable name), `transport: 'auto'`, one replica, and
  `activeRevisionsMode: 'Single'` because sticky sessions require single-revision mode.
- The **startup probe** allows 10 s + 10 × 30 s = **310 s** on `/healthz`. The server has no
  DB-coupled health check by design; it simply does not listen until migrations, demo seeding, and
  room rehydration finish, so the probe budget must cover the legitimate ~90 s cold path.
- Azure SQL uses `GP_S_Gen5` capacity 2 with `useFreeLimit: true`,
  `freeLimitExhaustionBehavior: 'AutoPause'`, 32 GiB max size, and local backup redundancy. The
  free-tier auto-pause delay is fixed at 15 minutes.
- Log Analytics is free for **5 GB per billing account per month**; the workspace is hard-capped
  at `workspaceCapping.dailyQuotaGb: 0.16` (**~0.16 GB/day ≈ 5 GB/month**), a hard stop that keeps
  the workspace inside the grant rather than a billing alert.
- The SQL **connection string is a Container App secret** (`configuration.secrets`), referenced by
  the `ConnectionStrings__Karaokay` env entry through `secretRef`; the SQL password therefore never
  appears in revision metadata or plain `az containerapp show` output. `sqlAdminPassword` stays a
  `@secure()` bicep parameter for the SQL server resource itself.

## Consequences

**Positive**

- One codebase still runs both modes: PostgreSQL + full ingestion for self-host, SQL Server +
  static demo assets for the public demo. Provider selection is configuration, not a branch in the
  domain.
- The first query after an idle database pauses succeeds through the retry window instead of
  surfacing `40613`; the web client's branded state explains the wait.
- The API never serves song bytes in cloud mode, so the demo's bandwidth and cold-start cost are
  bounded by JSON + SignalR, and the media story is provable by two independent tests.
- Direct SignalR ingress keeps the ADR-001 single-replica model intact and avoids a second proxy
  hop.
- The deploy is reproducible from the workflow and needs no committed live URL or registry secret;
  the weekly smoke turns a broken demo into a red badge instead of a surprise for a recruiter.
- The blueprint no longer points at files the platform does not read.

**Negative / Accepted risks**

- **Two migration sets to maintain.** A model change must generate a PostgreSQL migration and a
  SQL Server migration. The provider-matrix tests and the architecture rule that keeps the
  SQL Server assembly free of application dependencies are the guardrails.
- **The SQL Server end-to-end matrix runs in CI only.** Docker is unavailable on the development
  machine used for this slice, so the local runs show the PostgreSQL path and the Docker-gated
  tests are skipped locally (`47` skips, `397` tests with Docker). CI is the authority for the
  SQL Server provider and the retry simulation.
- **The cloud profile is intentionally less capable.** No YouTube ingestion and no media endpoints
  in the demo. Accepted: the portfolio demo needs a reliable, zero-egress party loop, and
  self-hosting is where the full media pipeline lives.
- **Cold boot can still exceed 90 s** on an unlucky wake (SQL contention, image pull on a fresh
  node). The budget is a documented expectation, not a hard SLA; the weekly job is the early
  warning.
- **The service principal is a long-lived secret** (`AZURE_CREDENTIALS`) rather than OIDC
  federation. Accepted for a single-operator deployment; OIDC is a follow-up improvement, not a
  requirement for the demo.
- **The public GHCR package is pullable by anyone.** It contains no secrets (the connection string
  is an environment variable), and a public portfolio image is acceptable; the private+PAT path is
  documented for operators who disagree.

**Governance**

- Slice 3 review **M2/M3** are closed by [ADR-011](011-stage-claim-and-room-lifecycle.md); this ADR
  does not reopen them.
- `docs/ARCHITECTURE.md` moves to **v1.5** with the §4.3 join-denial semantics, the Slice 6a
  completion note, and the filename reconciliation. The Slice 6a definition of done is unchanged.
- The live URL is an operational artifact, not a repository fact: the README placeholder is
  replaced only after a successful deployment.

## Alternatives considered

| Alternative | Why rejected |
|---|---|
| Keep both migration sets in `Karaokay.Infrastructure` and select by folder | EF Core filters discovered migrations by context type, not folder. `MigrateAsync` would apply or reject the wrong history; the separate assembly is the supported isolation mechanism. |
| Keep EF Core's default 6 retries / 30 s cap | The minimum cumulative window is well short of a 60 s SQL wake, so the first request after idle can still fail. The tuned 9 × 10 s budget is the documented fix for this exact tier. |
| Let the cloud profile run without a database as a graceful demo | Silent in-memory rooms after a restart look like data loss and hide a misconfigured deployment. Fail-fast is the honest behavior for a public URL. |
| Serve demo media through the API with `EnableMediaEndpoints=true` | Every song would cross the scale-to-zero container, adding egress and a per-song cold-start path, and would duplicate bytes already shipped in the SPA. |
| Reverse-proxy `/api`/`/hubs` through Static Web Apps | SWA is not the WebSocket-safe ingress the single-replica SignalR design needs; the direct ACA origin is the same path used locally and in the live smoke. |
| Same-origin SPA + API in one Container App (serve `wwwroot` from the API) | Would put all static asset traffic behind the scale-to-zero API and lose SWA's free CDN/TLS. It is the right shape for self-hosting (ADR-009), not for the public demo. |
| Bake the API URL at image build time | The SPA is a separate artifact on a separate host; the URL is known only after the ACA deployment, so the workflow builds `dist/` after reading the deployment outputs. |
| Commit the live URL and rely on the deploy workflow to keep it current | The repo has not deployed yet and the URL is operator-specific. A marked placeholder plus a gated smoke avoids claiming a URL that does not exist. |
| Deploy on every push to main from day one | A push-triggered deploy spends free-tier resources and requires secrets to exist on every fork/branch. Manual dispatch is the safe default; the comment shows the one-line change. |
| Private GHCR package with a PAT stored in Azure | Adds a long-lived secret and rotation burden for no confidentiality gain on a public portfolio project; documented as an opt-in. |

## Validation plan

- `dotnet build` is clean; the Docker-gated suite includes the provider matrix (PostgreSQL and SQL
  Server), the cloud-isolation test, the retry simulation, the room lifecycle/rate-limit tests, and
  the new claim tests. Locally Docker is unavailable, so those `47` tests skip; CI runs them.
- `CloudIsolationIntegrationTests` asserts the cloud profile's provider, disabled YouTube/media
  routes, and fail-fast behavior.
- `SqlServerRetryIntegrationTests` injects `40613`/`40197` through the test interceptor and proves
  the first query after a simulated pause succeeds within the 61 s window.
- Vitest covers `apiBaseUrl`, `coldStart`, and `stageClaim`; the default Playwright lane covers the
  offline flows, and the live smoke covers the deployed cross-origin path.
- `az bicep build` was not available on the development machine used for this slice, so the
  template is written against the cited stable API versions and is validated by the first
  `deploy-demo.yml` run (the deploy fails before creating dependent resources if a parameter or
  property is wrong).
- `docs/PROJECT_STATE.md`, `docs/ARCHITECTURE.md`, `docs/review/slice-3-review.md`, and
  `docs/review/slice-6a-review.md` record the completion and the residual backlog.
