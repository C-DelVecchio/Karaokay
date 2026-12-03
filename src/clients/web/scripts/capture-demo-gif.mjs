#!/usr/bin/env node
/**
 * Regenerates the README demo GIF from the real web stage.
 *
 * The repository does not commit the GIF: ADR-004's binary-media guard only allowlists
 * `public/demo-tracks`, and a UI recording is not a demo track. This script therefore writes the
 * artifact to the git-ignored `artifacts/` directory (override with `--output`). Run it from the
 * repository root or via `npm --prefix src/clients/web run demo:gif`.
 *
 * What it does:
 *   1. builds the SPA when `dist/` is missing (skip with `--skip-build`);
 *   2. starts `vite preview` on 127.0.0.1:4173 (the Playwright default port);
 *   3. records the local stage demo with Playwright video capture;
 *   4. converts the WebM to a small GIF with FFmpeg's palette filter.
 */

import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, rmSync } from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright';

const webRoot = path.resolve(import.meta.dirname, '..');
const repoRoot = path.resolve(import.meta.dirname, '../../../..');
const port = Number(process.env.KARAOKAY_GIF_PORT ?? 4173);
const baseUrl = `http://127.0.0.1:${port}`;

function parseArgs(argv) {
  const options = {
    output: path.join(repoRoot, 'artifacts', 'karaokay-demo.gif'),
    skipBuild: false,
    seconds: 8,
  };

  for (let index = 0; index < argv.length; index++) {
    const argument = argv[index];
    if (argument === '--output') {
      options.output = path.resolve(argv[++index]);
    } else if (argument === '--skip-build') {
      options.skipBuild = true;
    } else if (argument === '--seconds') {
      options.seconds = Math.max(2, Number(argv[++index]) || 8);
    } else if (argument === '--help' || argument === '-h') {
      console.log('Usage: node scripts/capture-demo-gif.mjs [--output <file.gif>] [--seconds 8] [--skip-build]');
      process.exit(0);
    }
  }

  return options;
}

const options = parseArgs(process.argv.slice(2));

function run(command, args, runOptions = {}) {
  const result = spawnSync(command, args, {
    cwd: webRoot,
    stdio: 'inherit',
    ...runOptions,
  });
  if (result.status !== 0) {
    throw new Error(`${command} ${args.join(' ')} failed with exit code ${result.status}`);
  }
}

async function waitForServer(url, timeoutMs = 60_000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const response = await fetch(url);
      if (response.ok) {
        return;
      }
    } catch {
      // Preview is still starting.
    }
    await new Promise((resolve) => setTimeout(resolve, 250));
  }
  throw new Error(`Timed out waiting for ${url}`);
}

async function main() {
  if (!options.skipBuild && !existsSync(path.join(webRoot, 'dist', 'index.html'))) {
    console.log('[demo-gif] dist/ is missing; building the SPA first');
    run('npm', ['run', 'build']);
  }

  mkdirSync(path.dirname(options.output), { recursive: true });
  const videoDir = path.join(repoRoot, 'artifacts', 'demo-gif-video');
  rmSync(videoDir, { recursive: true, force: true });
  mkdirSync(videoDir, { recursive: true });

  console.log(`[demo-gif] starting vite preview on ${baseUrl}`);
  const preview = spawn(
    'npm',
    ['run', 'preview', '--', '--host', '127.0.0.1', '--port', String(port), '--strictPort'],
    { cwd: webRoot, stdio: 'inherit' },
  );

  try {
    await waitForServer(`${baseUrl}/`);

    const browser = await chromium.launch({
      args: ['--mute-audio', '--autoplay-policy=no-user-gesture-required'],
    });
    const context = await browser.newContext({
      viewport: { width: 1280, height: 720 },
      recordVideo: { dir: videoDir, size: { width: 1280, height: 720 } },
    });
    const page = await context.newPage();

    // Local demo mode: the stage does not need a room or a running API.
    await page.route('**/api/rooms', async (route) => {
      if (route.request().method() !== 'POST') {
        await route.continue();
        return;
      }
      await route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: 'Room creation disabled for the demo recording', status: 503 }),
      });
    });

    await page.goto(`${baseUrl}/stage`, { waitUntil: 'networkidle' });
    await page.getByRole('button', { name: 'Click to Enable Stage Audio' }).click();
    await page.getByRole('button', { name: /Twinkle Variations/ }).click();
    await page.locator('main.stage').waitFor({ state: 'visible' });
    await page.waitForFunction(
      () => document.querySelector('main.stage')?.getAttribute('data-phase') === 'playing',
      undefined,
      { timeout: 30_000 },
    );
    await page.waitForTimeout(options.seconds * 1_000);

    const video = page.video();
    await context.close();
    await browser.close();

    const videoPath = await video?.path();
    if (!videoPath || !existsSync(videoPath)) {
      throw new Error('Playwright did not produce a video recording.');
    }

    console.log(`[demo-gif] converting ${videoPath} -> ${options.output}`);
    run('ffmpeg', [
      '-y',
      '-i', videoPath,
      '-vf',
      'fps=12,scale=960:-1:flags=lanczos,split[s0][s1];[s0]palettegen=max_colors=128[p];[s1][p]paletteuse=dither=bayer:bayer_scale=5',
      '-loop', '0',
      options.output,
    ]);

    console.log(`[demo-gif] wrote ${options.output}`);
    console.log('[demo-gif] the GIF is intentionally git-ignored; see docs/adr/016 for the policy.');
  } finally {
    preview.kill('SIGTERM');
  }
}

main().catch((error) => {
  console.error('[demo-gif] failed:', error);
  process.exit(1);
});
