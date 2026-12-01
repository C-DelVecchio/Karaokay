# Slice 6b Review — Self-Hosted Deployment, API-Served SPA & Dev-LAN Phone Flow

- **Date:** 2026-11-30
- **Scope:** the full uncommitted Slice 6b diff: `scripts/proxmox/create-karaokay-lxc.sh`,
  `provision-karaokay.sh`, and `karaokay-api.service`; `scripts/deploy-selfhost.sh`; the Api's
  `wwwroot` serving and custom fallback, gated `UseForwardedHeaders`, and
  `appsettings.selfhost.json`; the AppHost secret parameter and `<UserSecretsId>`s; the web
  client's `dev:lan` script, `changeOrigin: false` proxy, and
  `e2e/selfhost-production.spec.ts`; the new integration tests; the CI shellcheck step; and the
  documentation refresh — reviewed against [ARCHITECTURE.md](../ARCHITECTURE.md) v1.6 §7,
  [ADR-009](../adr/009-self-hosted-lxc-behind-reverse-proxy.md),
  [self-hosting.md](../self-hosting.md), and the carried-forward M6 entry in
  [PROJECT_STATE.md](../PROJECT_STATE.md)
- **Follow-up:** two audit rounds. The first found the documented user-secrets flow was not
  actually functional (missing `UserSecretsId`s) plus three correctness/cleanup nits; all four
  fixes were applied in the reviewed change. The second round re-read the fixes and re-ran the
  full matrix, returning **SHIP-WITH-NITS**. The conscious backlog and blind spots are in §d/§e.
  Nothing here is committed by this record.

## a) Verdicts

**Backend and infrastructure audit — SHIP-WITH-NITS.** The deployment shape matches ADR-009: one
unprivileged LXC, bare-metal systemd, NPM-owned TLS, one same-origin upstream, loopback-only
PostgreSQL, and forwarded headers that are only trusted from the configured proxy IP. The
provisioner is genuinely idempotent (stored password reuse, role/database alignment, env-file
rewrite), the unit is installed and enabled but deliberately not started, and the deploy script's
rsync split (app root without `--delete`, `wwwroot` with it) is the right ownership boundary. The
one audit blocker was configuration plumbing, not architecture: the README-documented
`dotnet user-secrets` flow could not work without a `UserSecretsId`, and the AppHost's Aspire
user-secrets manager was therefore the Noop implementation. Fixed and smoke-proven.

**Scripts and operator-path audit — SHIP-WITH-NITS.** The create script's argument surface is
narrow and correct (only `--provisioner`), re-running against an existing CTID skips creation, and
the env-var forwarding is conditional. The first version forwarded every prompted answer
unconditionally: the public-URL prompt carried a non-empty default, so accepting it on a re-run
bypassed/overwrote the provisioner's stored value, and the NPM IP had to be re-entered every run
(an empty answer hit `die` before `pct exec`). The script now forwards each variable only when the
answer is non-blank. The NPM-IP prompt also claimed a "provisioner default" that does not exist —
the provisioner requires it on a first run — now reworded (N1, fixed). The shell scripts, unit, and
deploy flow are otherwise sound.

**Web audit — SHIP-WITH-NITS.** The dev-LAN fix is minimal and preserves default behavior:
`dev:lan` is an opt-in host binding, the shared proxy object flips `changeOrigin` for both
`server` and `preview`, and `PublicBaseUrl` still wins in production/self-host. The new e2e spec
is genuinely hermetic (builds its own bundle into a temp content root, no Vite proxy, DB-less API
on an ephemeral port) and decodes the QR rather than trusting a string helper. The SPA fallback is
segment-aware rather than a prefix check; the audit pinned that semantics with tests, including the
lookalike paths and the API/hub 404s. The one accepted sharp edge is dotted unknown paths (N3).

**Both lanes are green on the reviewed tree.** `dotnet build` is clean with 0 warnings.
`dotnet test` reports **357 passed / 48 Docker-gated skipped** locally (242 unit, 13 architecture,
102 integration). Vitest reports **186 passed / 20 files**. The default Playwright lane is
**16/16**, including the three new `selfhost-production` tests, green twice with 8 workers and no
stray processes or temp directories.

## b) Fixes applied during review

| # | Fix | Where |
|---:|---|---|
| 1 | **`<UserSecretsId>` added to the AppHost and Api projects (the audit blocker).** Without it the README's `dotnet user-secrets --project src/apps/Karaokay.Api ...` instructions could not work, and the AppHost parameter's Aspire user-secrets manager was `Noop` instead of the persistent implementation. Both project files now carry GUIDs; `dotnet user-secrets set/list/remove` was smoke-tested against the AppHost, and the dashboard-entered parameter persists. The documented `Parameters:postgres-password` flow is now the real one. | `src/apps/Karaokay.AppHost/Karaokay.AppHost.csproj`, `src/apps/Karaokay.Api/Karaokay.Api.csproj`; `AppHostConfigurationTests` |
| 2 | **Create-script re-runs no longer clobber stored values.** The first version forwarded every prompted answer unconditionally: the public-URL prompt's non-empty default meant accepting it on a re-run bypassed/overwrote the provisioner's stored value, and the NPM IP had to be re-entered on every run (a blank answer hit `die` before `pct exec`). The script now forwards each variable only when the answer is non-blank, so a re-run's Enter keeps the value already stored in `/etc/karaokay/karaokay.env`; the NPM IP remains required on the first run. | `scripts/proxmox/create-karaokay-lxc.sh` |
| 3 | **SPA fallback segment semantics pinned.** The custom fallback returns 404 for `/api` and `/hubs` on segment boundaries, 405 for non-GET/HEAD, the shell for unknown extensionless paths, and 404 for unknown dotted paths. New tests assert `/apifoo` and `/hubsX` still serve the shell while `/api/unknown` and `/hubs/unknown` stay 404, so a future "simplification" to a prefix check fails loudly. | `src/apps/Karaokay.Api/Program.cs`; `SelfHostingIntegrationTests` |
| 4 | **Aspire Docker-skip path disposes before skipping.** The Docker-gated AppHost test catches a startup failure locally and skips, but the first version left a partially started `DistributedApplication` (and its container resources) alive. It now disposes the app before `Skip.If`, so a Docker-less developer run does not leak containers or sockets. | `src/tests/Karaokay.IntegrationTests/AppHostConfigurationTests.cs` |

## c) Verification matrix on the reviewed tree

- `dotnet build karaokay.sln` — **0 warnings, 0 errors**.
- `dotnet test` — **357 passed / 48 skipped** locally: 242 unit, 13 architecture, 102 integration
  passed, 48 Docker-gated integration tests skipped. The 48 container-backed tests run in CI; this
  record makes no local claim about them.
- Vitest — **186 passed / 20 files**.
- Default Playwright lane — **16/16**, run twice with 8 workers; includes the three
  `selfhost-production` tests (SPA shell, QR decode to the https public URL, second-context join
  and queue). No stray processes or temp directories after either run.
- Scripts — `shellcheck` 0.10.0 clean and `bash -n` clean on `create-karaokay-lxc.sh`,
  `provision-karaokay.sh`, and `deploy-selfhost.sh`.
- Unit file — `systemd-analyze verify` clean on a copy whose `ExecStart` is `/bin/true`. The real
  unit only fails verification on this development box because its `dotnet` is snap-installed and
  `/usr/bin/dotnet` is absent; the LXC provisioner installs the Microsoft package, whose path is
  `/usr/bin/dotnet`.
- Provisioner/unit parity — the embedded heredoc is byte-identical to the standalone unit
  (`SelfHostingScriptsTests`), so the executed copy cannot drift from the reviewed file.
- Forwarded headers — trusted `X-Forwarded-Proto/Host` produce
  `https://karaokay.delvserv.duckdns.org/remote?code=...`; `PublicBaseUrl` still wins when both are
  present; an unconfigured trust list ignores the headers entirely (`QrJoinUrlTests`).
- Self-host CORS — a preflight from the public origin is allowed and a foreign origin is not
  (`SelfHostingIntegrationTests`).

## d) Consciously carried backlog

- **N1 — create-script NPM-IP prompt wording.** The prompt said a blank used "the provisioner
  default", but the provisioner has no NPM-IP default and exits on a first run without one.
  **Fixed in this same change:** the prompt now says blank keeps the value already stored in the
  container and is required on the first run.
- **N2 — AppHost Aspire happy path unproven locally.** The Docker socket is permission-denied on
  the review machine, so the new `Aspire.Hosting.Testing` test skips after about a minute instead
  of exercising the container. CI with `CI=true` is its first real execution and hard-fails rather
  than skipping; the PostgreSQL image pull and container start must fit inside the test's
  five-minute health deadline. Watch that first CI run.
- **N3 — fallback `{*path:nonfile}` 404s unknown dotted paths.** `/foo.bar` does not reach the SPA
  shell because the fallback pattern rejects paths that look like files. No client route contains
  a dot, so this is documented behavior rather than a defect; changing it would mean replacing the
  framework pattern with an explicit route and re-proving the `/api`/`/hubs` exclusions.
- **N4 — selfhost CORS list retains a loopback dev origin.** The env file overrides only
  `Cors__AllowedOrigins__0`: index `__0` replaces `http://localhost:5173` with the public origin,
  `http://127.0.0.1:5173` survives from the JSON array, and `__2` repeats the public origin, so the
  effective list is `[public, http://127.0.0.1:5173, public]`. One loopback origin remains; the
  deployment is same-origin, so this is harmless and documented in `self-hosting.md` §6 rather than
  "fixed" by adding further index overrides.

## e) Verification blind spots

- **Docker-gated lanes did not execute locally.** All 48 container-backed tests skip on the review
  machine, including the new AppHost boot test (about a one-minute skip), the PostgreSQL and SQL
  Server provider matrices, cloud isolation, lifecycle, rate-limit, and retry simulation. A local
  green run proves the non-container half only; CI is the authority.
- **The clean-host acceptance path is manual.** LXC creation on a real Proxmox VE host, provisioner
  idempotency on a second run, ufw/PG reachability, NPM/Let's Encrypt/websocket configuration, the
  on-LAN and cellular phone join-sing flows, the `dev:lan` phone flow, and `pg_dump`/media restore
  are the operator's checklist in [self-hosting.md §11](../self-hosting.md#11-acceptance-checklist).
  None of it is simulated by the repository tests.
- **`systemd-analyze verify` was not run on a real LXC.** The `/bin/true` copy proves the unit
  syntax and directive relationships; the real path, runtime user, and environment-file readability
  are only proven during provisioning.
- **`deploy-selfhost.sh` has not run end-to-end.** Its local pieces (publish, `npm ci`, build) are
  covered by the normal lanes, but the SSH/rsync/chown/restart/health sequence needs a provisioned
  target.

## f) Carry-forward and delivery status

**M6 is CLOSED by this slice.** Both halves landed: the provisioner generates a unique PostgreSQL
password once into `/etc/karaokay/karaokay.env` and reuses it, and the AppHost replaces the
committed literal with `AddParameter("postgres-password", secret: true)`, backed by the new
`<UserSecretsId>`s and a one-time `docker volume rm karaokay-postgres-data` for machines that ran
the old literal. The source-scan test pins the no-literal property and the Docker-gated Aspire test
is designed to prove (first execution in CI; see N2) that a supplied password reaches a healthy,
migrated API.

The Slice 3 majors are now all closed: M2/M3 by Slice 6a, M4/M5 by Slice 4, and M6 here. The
deployment is delivered but not operated: clean-host LXC creation and the public NPM/phone
acceptance remain the operator's checklist, so this record claims a reviewed, tested installation
path — not a proven live host.

Documentation landed in the same change: `self-hosting.md` is now the delivered operator guide
with actual commands and behavior; `ARCHITECTURE.md` is v1.6 with the custom-fallback and
forwarded-header reconciliations; `PROJECT_STATE.md` is refreshed through Slice 6b; and the Slice 3
walkthrough carries one additive 2026-11-30 note recording the `dev:lan` fix.

## g) 2026-11-30 independent re-audit

**Verdict: SHIP-WITH-NITS.** This section is additive; the body above is unchanged.

### Claim partially refuted

- **§b#3's 405/dotted-path assertions did not exist.** `SelfHostingIntegrationTests` now asserts
  (a) a POST to an unknown extensionless path returns **405** and (b) `/foo.bar` returns **404**
  rather than the SPA shell, pinning the documented N3 behavior so a future simplification fails
  loudly.

### Follow-up fixes applied

- **M1 (shared deployment work)** — the cloud API now trusts ACA's forwarded headers via
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (rightmost `X-Forwarded-For` entry, ingress-only
  reachability), contrasting with the self-host explicit `ForwardedHeaders:KnownProxies` list;
  recorded in ADR-012 §4a and ARCHITECTURE §7.
- **m2** — `.dockerignore` excludes the API's local `wwwroot` staging area.
- **m3** — the SQL connection string is a Container App secret referenced by `secretRef`.
- **m6** — the AppHost boot test uses the isolated `karaokay-postgres-data-e2e-test` volume via a
  `Postgres:DataVolumeName` configuration seam.
- **Doc correction** — the stale `ClearForwardedHeaders()` wording (the method does not exist on
  net10) is fixed in ADR-009 and ARCHITECTURE §7 alongside this addendum.

### Verification

- Same run as the Slice 6a addendum: `dotnet build karaokay.sln` **0 warnings, 0 errors**;
  `dotnet test` **371 passed / 48 skipped**. The new 405/dotted-path assertions execute in the
  local lane.
