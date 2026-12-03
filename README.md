# Karaokay

[![CI](https://github.com/C-DelVecchio/Karaokay/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/C-DelVecchio/Karaokay/actions/workflows/ci.yml)

Browser-based karaoke party app: a .NET API (`src/apps`, `src/core`), a React/Vite web client
(`src/clients/web`), an Android TV client with a native C++ Oboe audio engine
(`src/clients/stage-android`, Slice 7 audio engine — see
[ADR-014](docs/adr/014-slice-7-native-audio-implementation.md); Slice 8 TV stage — see
[ADR-015](docs/adr/015-slice-8-android-stage-implementation.md), and its
[README](src/clients/stage-android/README.md)), and tests under `src/tests`.

The CI badge is the real lane on `main` (build, .NET tests, Vitest, Playwright, and the
binary-media guard). The live-smoke badge stays a placeholder until the Azure demo is deployed,
like the live URL below.

## Architecture at a glance

```mermaid
flowchart LR
  Phone["Phone remote<br/>React"] <-->|SignalR /hubs/stage| Hub["StageHub"]
  Stage["Browser stage<br/>React + Web Audio + Canvas"] <-->|SignalR /hubs/stage| Hub
  TV["Android TV stage<br/>SkiaSharp + Oboe"] <-->|SignalR /hubs/stage| Hub
  Hub --> Api["ASP.NET Core API"]
  Api --> Db[("PostgreSQL / Azure SQL")]
  Api --> Library["Media library<br/>synthetic demo tracks"]
  Api --> Yt["yt-dlp + FFmpeg<br/>(optional YouTube)"]
  Stage -.->|static /demo-tracks| Library
```

One room, one authoritative server state: phones and stages exchange sequence-numbered queue
deltas and playback snapshots through `StageHub`, while the media library (or the optional
YouTube pipeline) supplies the audio and lyric timeline. The full blueprint is
[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md); Slice 8's cross-cutting hardening is §7's final
row and is recorded in [ADR-016](docs/adr/016-slice-8-cross-cutting-hardening.md).

## Live demo

> **Placeholder — fill this in after the first deployment.** The Azure demo is deploy-ready but
> **not yet deployed**: the URL and badge below are placeholders until an operator runs
> [`deploy-demo.yml`](.github/workflows/deploy-demo.yml) with the repository secrets listed in the
> quickstart.
>
> **Live URL:** [`https://<your-swa-name>.azurestaticapps.net`](https://<your-swa-name>.azurestaticapps.net)
> — replace after the first deploy.
>
> [![Live demo smoke](https://github.com/<owner>/<repo>/actions/workflows/live-smoke.yml/badge.svg)](https://github.com/<owner>/<repo>/actions/workflows/live-smoke.yml)
> — replace `<owner>/<repo>` with this repository's slug. The workflow is green (a no-op) until
> the `LIVE_DEMO_URL` secret exists, then it runs the weekly smoke.

The demo runs the same code as self-hosting on permanent Azure free tiers. It has a **two-layer
cold start**: the Container App scales to zero and Azure SQL auto-pauses when nobody is using the
site. The first load after idle can take **up to ~90 seconds** (roughly 5–30 s for the app and
30–60 s for the database). The web client shows the branded **"waking the stage…"** and
**"Waking database…"** states during that window instead of an error; every later page load is
ordinary warm-start latency. The weekly live smoke keeps the badge honest and proves a cold boot
still reaches a playing song.

### $0/month SKU choices

| Component | SKU / setting | Free allowance used |
|---|---|---|
| Azure Static Web Apps | **Free** | Static hosting + free managed TLS for the SPA and the bundled demo tracks. No App Service or Functions backend. |
| Azure Container Apps | **Consumption**, `minReplicas: 0`, `maxReplicas: 1`, sticky ingress | Per subscription: **180,000 vCPU-seconds**, **360,000 GiB-seconds**, and **2 million requests/month**. Scale-to-zero makes idle time free; one replica keeps SignalR correct without a backplane ([ADR-001](docs/adr/001-single-replica-signalr-azure.md)). |
| Azure SQL Database | **Free offer**, `GP_S_Gen5_2` (serverless General Purpose) | **100,000 vCore-seconds/month**, **32 GB data + 32 GB backup**, auto-pause after **15 minutes idle**, and `freeLimitExhaustionBehavior: AutoPause` pauses until the allowance resets instead of billing overages. |
| Log Analytics | **PerGB2018** with `workspaceCapping.dailyQuotaGb: 0.16` | **5 GB per billing account per month** free; the workspace is hard-capped at **~0.16 GB/day** so the cap stays inside the grant and proves the $0 claim. |

These are the same values documented beside each resource in
[`infra/azure/main.bicep`](infra/azure/main.bicep); that file is the source of truth if a portal
value and this table ever disagree.

### Deploy quickstart

Prerequisites: an Azure subscription, the Azure CLI, and a GitHub repository with Actions enabled.
Everything below runs from the repository root.

1. **Create a deployment service principal** and copy the JSON it prints into the
   `AZURE_CREDENTIALS` repository secret:

   ```bash
   az ad sp create-for-rbac --name karaokay-demo-deploy \
     --role contributor \
     --scopes /subscriptions/<subscription-id> \
     --json-auth
   ```

   (Older Azure CLI versions use `--sdk-auth`.)

2. **Set the SQL secrets** `SQL_ADMIN_LOGIN` and `SQL_ADMIN_PASSWORD`. Use a password without
   semicolons or braces; the bicep template embeds it in the Container App connection string.
   Optionally set `GHCR_PAT` if you keep the package private instead of making it public (see
   step 4 and the workflow header).

3. **Run the deploy workflow**: Actions → **Deploy demo** → *Run workflow*, optionally changing
   the resource group (`karaokay-demo`), region (`westeurope`), or name prefix. The workflow
   builds the image, pushes it to GHCR, deploys `infra/azure/main.bicep`, builds the SPA with
   `VITE_API_BASE_URL` pointing at the Container App, and uploads `src/clients/web/dist` to
   Static Web Apps.

4. **Make the GHCR package public.** The first run publishes
   `ghcr.io/<owner>/<repo>/api` as a **private** package by default, and a Container App cannot
   pull it anonymously, so that first run's health check may fail. Open GitHub → **Packages** →
   the `api` package → **Package settings** → **Change visibility** → **Public**, then re-run the
   workflow. (Alternative: set `GHCR_PAT` and wire registry credentials into `main.bicep` as the
   workflow header describes.)

5. **Copy the summary URLs.** Set the `LIVE_DEMO_URL` repository secret to the Static Web App
   URL, then replace the placeholder URL and badge slug at the top of this README.

Cloud mode is deliberately isolated: `Features:EnableYouTubeIngestion=false` makes search and
enqueue unavailable, and `Features:EnableMediaEndpoints=false` makes all four media routes 404.
The browser stage resolves the bundled demo-song GUIDs to `/demo-tracks/...` on the Static Web
App, so **no song audio or lyrics travel through the API**; the Container App carries only JSON,
SignalR, and QR images. The API container still contains `demo-tracks` because the startup seeder
reads that folder to populate the `Songs` table, then rehydrates open rooms before it starts
listening. That startup work is why the first cold boot is allowed the full ~90 s budget.

## YouTube ingestion setup (development)

The API shells out to [yt-dlp](https://github.com/yt-dlp/yt-dlp) and FFmpeg for the optional
YouTube queue. Both are resolved from `PATH` by default, so install them first:

```bash
# Debian/Ubuntu
sudo apt-get install -y ffmpeg
# then install yt-dlp per its docs (e.g. pipx install yt-dlp)
```

Override the defaults per machine instead of editing
`src/apps/Karaokay.Api/appsettings.Development.json`. Configuration uses the standard .NET
environment-variable convention (`:` becomes `__`), for example:

```bash
YtDlp__ExecutablePath=/home/me/.local/bin/yt-dlp
YtDlp__FfmpegLocation=/usr/bin/ffmpeg
# Optional Node JS runtime for yt-dlp's player (name:path, repeated by index)
YtDlp__JsRuntimes__0=node:/home/me/.nvm/versions/node/v24/bin/node
```

The same keys can be stored with `dotnet user-secrets`:

```bash
dotnet user-secrets --project src/apps/Karaokay.Api set YtDlp:ExecutablePath /home/me/.local/bin/yt-dlp
dotnet user-secrets --project src/apps/Karaokay.Api set YtDlp:JsRuntimes:0 node:/usr/bin/node
```

Playwright end-to-end tests do not use the real binaries: they point `YtDlp__ExecutablePath` at the
deterministic shim in `src/clients/web/e2e/fixtures`.

## Demo GIF (generated, not committed)

The portfolio recording is produced from the real stage on demand instead of being stored in Git.
After `npm install` (and with `ffmpeg` on `PATH`), one command builds if needed, starts the preview
server, records the local demo with Playwright, and writes a palette-optimized GIF:

```bash
npm --prefix src/clients/web run demo:gif
```

The artifact lands at `artifacts/karaokay-demo.gif` (git-ignored). Pass `--output <file.gif>`,
`--seconds <n>`, or `--skip-build` to the underlying script
[`capture-demo-gif.mjs`](src/clients/web/scripts/capture-demo-gif.mjs). No GIF is committed:
ADR-004's binary-media guard only allowlists `public/demo-tracks`, and this is UI media, so
[ADR-016](docs/adr/016-slice-8-cross-cutting-hardening.md) records generator-only delivery.

## Project docs

- [`docs/PROJECT_STATE.md`](docs/PROJECT_STATE.md) — what exists today, with a guided tour.
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — the master blueprint; Slice 8 is §7's final row.
- [`docs/tv-checklist.md`](docs/tv-checklist.md) — the manual Android TV acceptance checklist.
- [`docs/self-hosting.md`](docs/self-hosting.md) — the Proxmox LXC deployment guide.

### Architecture decision records

ADRs are short, immutable notes: context, decision, consequences. Start with
[ADR-001](docs/adr/001-single-replica-signalr-azure.md); the full index follows.

| ADR | Decision |
|---|---|
| [001](docs/adr/001-single-replica-signalr-azure.md) | Single-replica SignalR on Azure |
| [002](docs/adr/002-android-oboe-hdmi-usb-drift.md) | Android Oboe full-duplex and HDMI clock drift |
| [003](docs/adr/003-dual-mode-stage-web-vs-native.md) | Dual-mode stage: web vs native |
| [004](docs/adr/004-dual-source-media-pipeline.md) | Dual-source media pipeline and the binary-media guard |
| [005](docs/adr/005-slice-1-blueprint-reconciliations.md) | Slice 1 blueprint reconciliations |
| [006](docs/adr/006-line-wrapping-ownership.md) | Line-wrapping ownership |
| [007](docs/adr/007-slice-4-5-deliverable-ordering.md) | Slice 4/5 deliverable ordering |
| [008](docs/adr/008-slice-4-playback-authority-decisions.md) | Playback authority decisions |
| [009](docs/adr/009-self-hosted-lxc-behind-reverse-proxy.md) | Self-hosted LXC behind a reverse proxy |
| [010](docs/adr/010-onyx-subprocess-dlc-extraction.md) | Onyx subprocess DLC extraction |
| [011](docs/adr/011-stage-claim-and-room-lifecycle.md) | Stage claim and room lifecycle |
| [012](docs/adr/012-slice-6a-cloud-persistence-and-deployment.md) | Cloud persistence and deployment |
| [013](docs/adr/013-sqlclient-invariant-globalization-override.md) | SqlClient invariant-globalization override |
| [014](docs/adr/014-slice-7-native-audio-implementation.md) | Slice 7 native audio implementation |
| [015](docs/adr/015-slice-8-android-stage-implementation.md) | Slice 8 Android stage implementation |
| [016](docs/adr/016-slice-8-cross-cutting-hardening.md) | Slice 8 cross-cutting hardening |

## Build and test

```bash
dotnet build karaokay.sln --nologo
dotnet test karaokay.sln --no-build --nologo
npm --prefix src/clients/web test
npm --prefix src/clients/web run build
```
