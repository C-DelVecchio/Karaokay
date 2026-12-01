# Slice 6a Review — Azure Zero-Cost Demo, Cloud Persistence & Room Hardening

- **Date:** 2026-11-28
- **Scope:** Slice 6a diff: config-driven EF provider and the separate SQL Server migrations
  assembly, Azure SQL retry tuning, the `cloud` profile and zero-egress media isolation, the
  one-stage-per-room claim, idle-room GC and room-creation rate limit, the web client's
  `VITE_API_BASE_URL`/cold-start/static-demo/claim work, `infra/azure/main.bicep` +
  `api.Dockerfile`, `deploy-demo.yml`, `live-smoke.yml`, and the README/ADR/state documentation —
  reviewed against [ARCHITECTURE.md](../ARCHITECTURE.md) v1.5 §1.2/§4.3/§5.2/§7,
  [ADR-001](../adr/001-single-replica-signalr-azure.md),
  [ADR-011](../adr/011-stage-claim-and-room-lifecycle.md),
  [ADR-012](../adr/012-slice-6a-cloud-persistence-and-deployment.md), and the
  [slice-3 review](slice-3-review.md) (M2/M3)
- **Follow-up:** both audits returned **SHIP-WITH-NITS**. All twelve backend fix items and the six
  web fix items listed below were applied in the reviewed change; the conscious backlog and the
  Docker-gated caveat are recorded in §e/§f. Nothing here is committed by this record.

## a) Verdicts

**Backend audit — SHIP-WITH-NITS.** The provider split is structurally sound: one
`KaraokayDbContext`, a configuration-selected provider, and a separate `Karaokay.Migrations.SqlServer`
assembly because EF Core filters migrations by context type rather than folder. The retry budget is
arithmetically pinned at 61 s, the cloud profile fails fast without a connection string, and the
media endpoints are gated so the cloud API cannot serve song bytes. The join/claim and room-GC code
reuses the existing room `CommandLock` instead of introducing a second concurrency model. The nits
were contract sharpness (denial side effects, group cleanup, gallery gating), fixture duplication,
and validation gaps — all fixed.

**Web audit — SHIP-WITH-NITS.** The cross-origin base-URL helper preserves every existing relative
path when unset, the cold-start states are testable pure timers, and the claim UI distinguishes a
fresh denial from a reconnect collision. The live spec is isolated from the default lane and its
zero-egress probe matches pathnames rather than hosts, so it survives `VITE_API_BASE_URL`. The nits
were lane hygiene (excluding the live spec, keeping the room limiter out of long Playwright flows)
and explanatory comments; all applied.

**Both lanes are green on the reviewed tree.** `dotnet build` is clean. `dotnet test` reports
**241 unit + 13 architecture + 95 integration passing**, with **47 Docker-gated tests skipped
locally** (396 with Docker; CI executes them). Vitest reports **186 tests in 20 files**. The default
Playwright lane is **13/13**. The live smoke is not part of those numbers: it is gated on
`LIVE_DEMO_URL` and the deployment is not live yet.

## b) Backend fixes applied

| # | Fix | Where |
|---:|---|---|
| 1 | **Denial contract carries no snapshot.** A denied stage join returns the failed `JoinAck` plus `HubError(StageAlreadyClaimed)` and nothing else. It is not registered as a participant, gets no `JoinedRoom` snapshot, and is not added to the room group; later commands fail `NotJoined`. | `Hubs/StageHub.cs` (`JoinRoom`); `StageHubJoinTests` |
| 2 | **Group cleanup on identity/role change.** Rejoining with a different display name or role removes the old participant, removes the connection from the group, and broadcasts `ParticipantLeft` before re-evaluating the join. A former guest denied as a stage therefore stops receiving room broadcasts. | `Hubs/StageHub.cs`; `StageHubJoinTests` |
| 3 | **`UpsertParticipant` cannot bypass the stage claim.** Guest upserts are claim-safe, and the stage path uses `HasOtherStage`/`TryRegisterStage` under `SyncRoot`; the defensive `TryRegisterStage` failure also returns the denial contract instead of a half-registered member. | `Features/RoomRegistry.cs`, `Features/RoomState.cs`; unit coverage |
| 4 | **`/video` is gated with the other media routes.** `Features:EnableMediaEndpoints=false` makes all four routes (`instrumental`, `vocals`, `lyrics`, `video`) return the same structured 404; the OpenAPI metadata still advertises 200/206 for the enabled profile. | `Endpoints/MediaEndpoints.cs`; `CloudIsolationIntegrationTests` |
| 5 | **Room-creation limit is configurable and disableable.** `RoomRateLimit:PermitLimit`/`WindowMinutes` bind from configuration; `PermitLimit <= 0` installs a no-op partition. The Playwright lane sets `RoomRateLimit__PermitLimit=0` so long room flows do not share one bucket. | `Features/RoomRateLimitOptions.cs`, `Endpoints/RoomRateLimiting.cs`; `RoomRateLimitIntegrationTests` |
| 6 | **Cloud profile fails fast without a connection string.** `ASPNETCORE_ENVIRONMENT=cloud` throws an actionable `InvalidOperationException` before the host starts when `ConnectionStrings:Karaokay` is empty. | `Program.cs`; `CloudIsolationIntegrationTests` |
| 7 | **`Database:Provider` validation.** When a connection string is configured, an unknown provider value fails startup instead of silently selecting the PostgreSQL default; unset/`postgres`/`sqlserver` are the accepted shapes. | `Persistence/DatabaseProviders.cs`, `Program.cs`; provider tests |
| 8 | **Single rate-limiter composition.** YouTube search/enqueue and room creation are registered in one `AddApiRateLimiting` call with one shared `RateLimitRejection` handler, avoiding order-dependent `AddRateLimiter` calls and inconsistent `429` bodies. | `Endpoints/ApiRateLimiting.cs`, `Endpoints/RateLimitRejection.cs` |
| 9 | **OpenAPI 200/206.** Media routes declare both the full and range responses for their content type, so the generated document describes range-capable delivery instead of a 200-only surface. | `Endpoints/MediaEndpoints.cs`, `openapi.json`, `schema.d.ts` |
| 10 | **Shared SQL Server fixture.** The SQL Server API host and provider matrix share one collection fixture (`SqlServerApiFixture` + `SqlServerCollection`) instead of starting a container per test class, matching the existing PostgreSQL fixture pattern. | `tests/Karaokay.IntegrationTests/SqlServerApiFixture.cs`, `SqlServerCollection.cs` |
| 11 | **New architecture rule.** The SQL Server migrations assembly is pinned to EF Core/migrations-only dependencies, so application/domain types cannot leak into the provider-specific migration project. | `tests/Karaokay.ArchitectureTests/ArchitectureRules.cs` |
| 12 | **Options validation at startup.** `RoomLifecycleOptions` requires positive idle minutes and sweep interval; `RoomRateLimitOptions` requires a positive window and documents `PermitLimit <= 0` as the disable switch. Validation runs with `ValidateOnStart`. | `Program.cs`, `Features/RoomLifecycleOptions.cs`, `Features/RoomRateLimitOptions.cs` |

## c) Web fixes applied

| Fix | Where / why |
|---|---|
| **Default-lane `testIgnore` for the live spec.** `e2e/live-demo-smoke.spec.ts` is excluded from `playwright.config.ts`; it runs only through `playwright.live.config.ts`, so the offline lane never depends on a deployment or on `LIVE_DEMO_URL`. | `playwright.config.ts`, `playwright.live.config.ts` |
| **Zero-egress media probe in the live smoke.** The spec records `/demo-tracks/` and `/api/songs/{id}/(instrumental|vocals|lyrics)` requests by pathname, requires the static stem and lyrics, and asserts the API media list is empty during playback. | `e2e/live-demo-smoke.spec.ts` |
| **Explanatory comments on the base-URL and cold-start seams.** `apiBaseUrl.ts` documents that an unset value preserves relative paths and that setting it during `npm run dev` bypasses the Vite proxy; `coldStart.ts` documents the 4 s stage→database threshold. | `src/lib/api/apiBaseUrl.ts`, `src/lib/coldStart.ts` |
| **Lane limiter override.** The Playwright command environment sets `RoomRateLimit__PermitLimit=0` (and the API is booted with it), so the long room-flow specs are not rejected by the production 6/10-minute bucket; production keeps the default. | Playwright API launcher / `npm run test:e2e` environment |
| **503 mock retained for hermeticity.** The room-creation tests keep a deterministic 503 simulation path rather than depending on a real exhausted code space, so the failure UI stays covered without flaky container state. | Remote/room tests |
| **Stage claim resync retry.** `stageClaim.ts` retries only a reconnect/resync denial, twice at 30 s, with a dismissible notice; a fresh page join never retries. This closes the M1 reconnect-denial risk identified by the web audit (a transport reconnect gets a new connection id while the server may still see the old one as the live stage). | `src/features/stage/stageClaim.ts`, `stageClaim.test.ts`, `StageShell`/`useStageRoom` wiring |

## d) Verification matrix on the reviewed tree

- `dotnet build karaokay.sln` — 0 warnings, 0 errors.
- `dotnet test` — **349 passed / 47 skipped** locally (241 unit, 13 architecture, 95 integration);
  **396 passed / 0 skipped** with Docker. The 47 skips are the container-backed suites, not
  failures.
- Vitest — **186 passed / 20 files**.
- Default Playwright lane — **13/13**.
- Cloud isolation — the four media routes 404, YouTube is disabled, and the cloud host refuses to
  start without `ConnectionStrings:Karaokay` (Docker-gated integration test).
- Live smoke — not executed locally (no `LIVE_DEMO_URL`); the spec skips without it. The workflow
  is a green no-op until the secret exists.
- Generated artifacts — `openapi.json`/`schema.d.ts` regenerated as part of the tree; the CI drift
  check remains the authority.

## e) Consciously carried backlog

These are known, accepted, and not blockers for the deploy-ready state:

- **`StageHub` uses `DateTime.UtcNow` for activity timestamps instead of the `TimeProvider` seam
  used by `PlaybackAuthority`/`RoomGarbageCollector`.** The collector has an injectable clock; the
  hub's `Touch` calls use wall clock. Tests drive the collector with a fake clock and tolerate the
  hub's real timestamps, but a fully deterministic lifecycle test would thread `TimeProvider`
  through the hub too.
- **Design-time connection-string literal duplication.** `KaraokayDbContextFactory` carries a
  SQL Server design-time fallback (`SqlServerDesignTimeConnectionString`) and the PostgreSQL
  fallback separately. They are never used at runtime, but a future provider change must update
  both literals.
- **Cold-start veil one-frame flash polish.** The veil is driven by a pure timer plus React state;
  a very fast first response can briefly mount the “waking the stage…” copy before `settle()` runs.
  It is cosmetic and only visible on a warm local API.
- **`RoomGarbageCollector` persist-failure test coverage.** The collector logs and keeps the room
  live when `SaveChanges` fails; the happy path, membership re-check, and eviction are unit-tested,
  but the SQL failure branch itself is not directly asserted (it needs a fault-injecting database
  fixture).
- **SQL Server end-to-end matrix executes in CI only.** Docker is unavailable on the development
  machine used for this slice, so the SQL Server provider/retry tests compile and skip locally.
  CI is the authority for those paths.
- **The architecture diagram (`docs/diagram.drawio` → exported PNG) is deferred by owner
  decision.** `docs/ARCHITECTURE.md` annotates it as consciously not delivered in Slice 6a rather
  than implying the asset exists; `docs/ARCHITECTURE.md` itself carries the current architecture.

## f) Verification blind spots

- **Docker-gated tests did not execute locally.** The **18 new container-backed integration tests**
  — 5 PostgreSQL matrix, 5 SQL Server matrix, 4 cloud isolation, 1 room lifecycle, 1 room rate
  limit, and 2 retry simulations — compile and skip without Docker. They run in CI, where the
  runner has Docker; a local “green” test run therefore proves the non-container half only. This is
  the same gate the Slice 4 review recorded, now covering both providers.
- **The live smoke cannot prove the deployment until the operator deploys.** `live-smoke.yml`
  skips green when `LIVE_DEMO_URL` is unset, so the badge is not evidence of a live site before the
  first deploy.
- **The bicep template was not locally compiled.** `az bicep build` was unavailable on the review
  machine; the template is written against the stable API versions cited in ADR-012 and the first
  `deploy-demo.yml` run is the validation gate. A parameter/property error fails the deployment
  before dependent resources are created.
- **Static Web App config delivery depends on Vite's public-folder copy.** `staticwebapp.config.json`
  lives in `public/` and is verified in `dist/` by the build; a future change to `publicDir` would
  silently drop cache headers/fallback/MIME rules.

## g) Carry-forward and deployment status

Slice 6a is **deploy-ready but not deployed**. The repository owns the bicep, Dockerfile,
workflows, tests, and documentation; the operator supplies `AZURE_CREDENTIALS`,
`SQL_ADMIN_LOGIN`, and `SQL_ADMIN_PASSWORD`, runs `deploy-demo.yml`, then sets `LIVE_DEMO_URL` and
replaces the README URL/badge placeholders. Until then the live smoke is intentionally inert and
the README says so.

Slice 3 review **M2** and **M3** are closed by this slice
([ADR-011](../adr/011-stage-claim-and-room-lifecycle.md)); M4/M5 were closed by Slice 4. The
remaining Slice 6b work (Proxmox LXC, systemd, NPM, dev-LAN flow, Docker self-host image) is
unchanged and stays specified in [`docs/self-hosting.md`](../self-hosting.md). The backlog in §e is
carried forward rather than rediscovered; none of it blocks the public demo.

## h) 2026-11-30 independent re-audit

**Verdict: SHIP-WITH-MAJOR** at the time of the re-audit; the one major (M1) is fixed below. This
section is additive; the body above is unchanged.

### Claims refuted by the re-audit

- **§b#6 "cloud fail-fast integration test" did not exist** in the reviewed tree.
  `CloudIsolationIntegrationTests` only boots against a live SQL Server. Now backed by
  `HostStartupValidationTests.CloudEnvironmentWithoutConnectionStringFailsFast`, which runs
  locally without Docker.
- **§b#7 "provider tests" did not exist** either: the `Database:Provider` startup validation had
  no test. Now backed by
  `HostStartupValidationTests.UnknownDatabaseProviderWithAConnectionStringFailsStartup` plus the
  `DatabaseProviders.IsKnown` theory covering unset/`postgres`/`sqlserver` and the rejects.

### Follow-up fixes applied

- **M1 (major) — the cloud demo limiter partitioned on the ingress IP.** `infra/azure/main.bicep`
  now sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`; ACA's hosting-level middleware consumes the
  rightmost `X-Forwarded-For` entry (ingress appends the true client IP) and the container is
  reachable only through ingress. `CloudForwardedHeadersIntegrationTests` proves rightmost-entry
  partitioning and that the header is ignored without the flag. The app's own
  `KnownProxies` middleware stays dormant in cloud, so nothing double-applies; ADR-012 §4a and
  ARCHITECTURE §7 record the reasoning.
- **m2 — the image could ship a local `wwwroot`.** Root `.dockerignore` now excludes
  `src/apps/Karaokay.Api/wwwroot/`.
- **m3 — the SQL password was a plain env value.** The whole connection string is now a Container
  App secret referenced by `secretRef`, so it is absent from revision metadata.
- **m6 — the AppHost test could poison the developer volume.** The Docker-gated boot test now uses
  `karaokay-postgres-data-e2e-test` through a `Postgres:DataVolumeName` configuration seam; the
  production default is unchanged, and a non-Docker model test pins the override.

### Verification

- `dotnet build karaokay.sln`: **0 warnings, 0 errors**.
- `dotnet test`: **371 passed / 48 skipped** (242 unit, 13 architecture, 116 integration), up from
  the 357/48 baseline. The skip count is unchanged at 48 (all pre-existing Docker-gated tests);
  all 14 new tests run locally rather than skipping.
- New local lanes: `HostStartupValidationTests` (11), `CloudForwardedHeadersIntegrationTests` (2),
  the two SPA-fallback assertions in `SelfHostingIntegrationTests`, and the AppHost volume-model
  test.
