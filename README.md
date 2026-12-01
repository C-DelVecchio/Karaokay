# Karaokay

Browser-based karaoke party app: a .NET API (`src/apps`, `src/core`), a React/Vite web client
(`src/clients/web`), an Android TV client with a native C++ Oboe audio engine
(`src/clients/stage-android`, Slice 7 — see [ADR-014](docs/adr/014-slice-7-native-audio-implementation.md)
and its [README](src/clients/stage-android/README.md)), and tests under `src/tests`.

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

## Build and test

```bash
dotnet build karaokay.sln --nologo
dotnet test karaokay.sln --no-build --nologo
npm --prefix src/clients/web test
npm --prefix src/clients/web run build
```
