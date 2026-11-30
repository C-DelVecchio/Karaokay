import { execSync, spawn, type ChildProcess } from 'node:child_process';
import {
  copyFileSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  rmSync,
} from 'node:fs';
import net from 'node:net';
import path from 'node:path';
import { expect, test, type APIRequestContext } from '@playwright/test';
import jsQR from 'jsqr';
import { PNG } from 'pngjs';

/**
 * Slice 6b production-serving smoke (docs/ARCHITECTURE.md §7).
 *
 * Unlike every other spec in this directory, this one does NOT go through the Vite dev/preview
 * proxy. It builds a real production bundle, stages it as `wwwroot` under a throwaway content root,
 * and boots the API in the `selfhost` environment so the SPA fallback, same-origin REST/SignalR,
 * and the configured `PublicBaseUrl` QR are exercised together.
 *
 * The lane already owns ports 5255 (API) and 4173 (preview), so this spec asks the OS for a free
 * ephemeral port and owns the process for the duration of the file. Serial mode guarantees the
 * build + server happen once (with `fullyParallel`, independent tests would each run the hooks).
 */
test.describe.configure({ mode: 'serial', timeout: 180_000 });

const webRoot = path.resolve(import.meta.dirname, '..');
const repoRoot = path.resolve(webRoot, '..', '..', '..');
const apiProject = path.join(repoRoot, 'src', 'apps', 'Karaokay.Api', 'Karaokay.Api.csproj');
const apiProjectDir = path.dirname(apiProject);
const mediaRoot = path.join(webRoot, 'public', 'demo-tracks');
const publicBaseUrl = 'https://karaokay.delvserv.duckdns.org';
const tempBase = '/tmp/opencode';
const tempPrefix = path.join(tempBase, 'karaokay-selfhost-e2e-');

let origin = '';
let contentRoot = '';
let apiProcess: ChildProcess | undefined;
let apiLog = '';
let apiExit: { code: number | null; signal: NodeJS.Signals | null } | null = null;

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => {
    setTimeout(resolve, ms);
  });
}

function appendApiLog(chunk: Buffer): void {
  apiLog += chunk.toString();
  // Keep the tail only: dotnet run + Kestrel can be chatty and a full buffer is never needed.
  if (apiLog.length > 40_000) {
    apiLog = apiLog.slice(-40_000);
  }
}

/**
 * Builds once, directly into the staged `wwwroot`.
 *
 * It still runs the package's `npm run build` (tsc + vite build), but pins Vite's outDir to the
 * temp content root instead of the shared `dist/`. The default lane's preview web server is serving
 * `dist/` concurrently, so rewriting it mid-lane would race unrelated specs; the emitted bundle is
 * byte-for-byte the production build either way.
 */
function buildProductionBundle(wwwroot: string): void {
  const command = `npm run build -- --outDir ${JSON.stringify(wwwroot)}`;
  try {
    execSync(command, { cwd: webRoot, env: process.env, stdio: 'pipe' });
  } catch (error) {
    const failure = error as { message?: string; stdout?: Buffer; stderr?: Buffer };
    throw new Error(
      'Building the production web bundle failed.\n'
        + `${failure.message ?? ''}\n`
        + `--- stdout ---\n${failure.stdout?.toString() ?? ''}\n`
        + `--- stderr ---\n${failure.stderr?.toString() ?? ''}`,
    );
  }

  if (!existsSync(path.join(wwwroot, 'index.html'))) {
    throw new Error(`vite build did not emit ${path.join(wwwroot, 'index.html')}.`);
  }
}

function findFreePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      server.close(() => {
        if (address && typeof address === 'object') {
          resolve(address.port);
        } else {
          reject(new Error('Could not determine a free localhost port for the selfhost smoke.'));
        }
      });
    });
  });
}

function startApi(stagedContentRoot: string, url: string): ChildProcess {
  apiLog = '';
  apiExit = null;

  const child = spawn(
    'dotnet',
    [
      'run',
      '--project',
      apiProject,
      '--configuration',
      'Release',
      '--no-launch-profile',
      // Everything after `--` is forwarded to the app; the content root must be the staged dir so
      // appsettings*.json and wwwroot are found there (never the repo's API project directory).
      '--',
      '--contentRoot',
      stagedContentRoot,
    ],
    {
      cwd: stagedContentRoot,
      env: {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: 'selfhost',
        ASPNETCORE_URLS: url,
        ASPNETCORE_CONTENTROOT: stagedContentRoot,
        // DB-less fallback: in-memory rooms + the filesystem demo library, exactly like the lane.
        ConnectionStrings__Karaokay: '',
        MediaRoot: mediaRoot,
        PublicBaseUrl: publicBaseUrl,
        RoomRateLimit__PermitLimit: '0',
      },
      // A new process group lets afterAll kill `dotnet run`'s child app together with the launcher.
      detached: process.platform !== 'win32',
      stdio: ['ignore', 'pipe', 'pipe'],
    },
  );

  child.stdout?.on('data', appendApiLog);
  child.stderr?.on('data', appendApiLog);
  child.once('exit', (code, signal) => {
    apiExit = { code, signal };
  });

  return child;
}

async function waitForHealthy(request: APIRequestContext): Promise<void> {
  test.setTimeout(240_000);
  const deadline = Date.now() + 180_000;

  while (Date.now() < deadline) {
    if (apiExit) {
      throw new Error(
        `Karaokay API exited before becoming healthy (${JSON.stringify(apiExit)}).\n${apiLog}`,
      );
    }

    try {
      const response = await request.get(`${origin}/healthz`, { timeout: 5_000 });
      if (response.ok()) {
        return;
      }
    } catch {
      // Not listening yet; keep polling until the deadline.
    }

    await delay(500);
  }

  throw new Error(`Karaokay API did not become healthy at ${origin}/healthz within 180s.\n${apiLog}`);
}

async function waitForExit(child: ChildProcess, timeoutMs: number): Promise<boolean> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (child.exitCode !== null || child.signalCode !== null) {
      return true;
    }
    await delay(100);
  }
  return child.exitCode !== null || child.signalCode !== null;
}

async function stopApi(): Promise<void> {
  const child = apiProcess;
  apiProcess = undefined;
  if (!child || child.pid === undefined) {
    return;
  }

  const pid = child.pid;
  const signalGroup = (signal: NodeJS.Signals) => {
    try {
      if (process.platform === 'win32') {
        child.kill(signal);
      } else {
        process.kill(-pid, signal);
      }
    } catch {
      // Already gone: nothing to clean up.
    }
  };

  signalGroup('SIGTERM');
  if (!(await waitForExit(child, 5_000))) {
    signalGroup('SIGKILL');
    await waitForExit(child, 5_000);
  }
}

test.beforeAll(async ({ request }) => {
  test.setTimeout(240_000);

  mkdirSync(tempBase, { recursive: true });
  contentRoot = mkdtempSync(tempPrefix);

  const wwwroot = path.join(contentRoot, 'wwwroot');
  buildProductionBundle(wwwroot);

  // The staged content root must carry the same configuration files a deploy would ship.
  copyFileSync(path.join(apiProjectDir, 'appsettings.json'), path.join(contentRoot, 'appsettings.json'));
  copyFileSync(
    path.join(apiProjectDir, 'appsettings.selfhost.json'),
    path.join(contentRoot, 'appsettings.selfhost.json'),
  );

  const port = await findFreePort();
  origin = `http://127.0.0.1:${port}`;
  apiProcess = startApi(contentRoot, origin);

  await waitForHealthy(request);
});

test.afterAll(async () => {
  test.setTimeout(60_000);
  await stopApi();

  if (contentRoot.length > 0) {
    rmSync(contentRoot, { recursive: true, force: true });
  }
});

test('serves the production SPA through the wwwroot fallback', async ({ request }) => {
  const response = await request.get(`${origin}/stage`);

  expect(response.status()).toBe(200);
  expect(response.headers()['content-type']).toContain('text/html');
  const body = await response.text();
  expect(body).toContain('<div id="root"></div>');
  expect(body).toContain('<title>Karaokay</title>');
});

test('stage QR encodes the configured public join URL', async ({ browser, request }) => {
  const context = await browser.newContext();
  const page = await context.newPage();

  try {
    await page.goto(`${origin}/stage`);
    const codeElement = page.locator('.stage-room-code');
    await expect(codeElement).toBeVisible({ timeout: 15_000 });

    const code = ((await codeElement.textContent()) ?? '').trim();
    expect(code).toMatch(/^[ABCDEFGHJKLMNPRSTUVWXYZ]{4}$/);

    const qrResponse = await request.get(`${origin}/api/rooms/${code}/qr`);
    expect(qrResponse.status()).toBe(200);
    expect(qrResponse.headers()['content-type']).toContain('image/png');

    const png = PNG.sync.read(Buffer.from(await qrResponse.body()));
    const decoded = jsQR(new Uint8ClampedArray(png.data), png.width, png.height);
    expect(decoded?.data).toBe(`${publicBaseUrl}/remote?code=${code}`);
  } finally {
    await context.close();
  }
});

test('production remote joins and queues same-origin against the API', async ({ browser }) => {
  const stageContext = await browser.newContext();
  const phoneContext = await browser.newContext();
  const stage = await stageContext.newPage();
  const phone = await phoneContext.newPage();

  try {
    await stage.goto(`${origin}/stage`);
    const codeElement = stage.locator('.stage-room-code');
    await expect(codeElement).toBeVisible({ timeout: 15_000 });
    const code = ((await codeElement.textContent()) ?? '').trim();

    await phone.goto(`${origin}/remote?code=${code}`);
    await expect(phone.locator('#room-code')).toHaveValue(code);
    await phone.locator('#display-name').fill('Ada');
    await phone.getByRole('button', { name: 'Join room' }).click();
    await expect(phone.locator('.lobby-code')).toHaveText(code);

    const twinkleRow = phone.locator('.library-row', { hasText: 'Twinkle Variations' });
    await expect(twinkleRow.getByRole('button', { name: 'Add to queue' })).toBeVisible();
    await twinkleRow.getByRole('button', { name: 'Add to queue' }).click();
    await expect(twinkleRow.getByRole('button', { name: /Added/ })).toBeVisible();

    // The stage sees the queued song through the same-origin SignalR hub served by this API.
    await expect(stage.locator('.stage-room-queue')).toContainText('Twinkle Variations', {
      timeout: 5_000,
    });

    await phone.getByRole('tab', { name: /Queue/ }).click();
    await expect(phone.locator('.queue-row')).toHaveCount(1);
    await expect(phone.locator('.queue-row')).toContainText('Twinkle Variations');
  } finally {
    await phoneContext.close();
    await stageContext.close();
  }
});
