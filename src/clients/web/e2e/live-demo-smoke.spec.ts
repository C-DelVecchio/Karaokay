import { expect, test, type Page } from '@playwright/test';

/**
 * Weekly live-demo smoke against the deployed Azure URL.
 *
 * Skipped unless `LIVE_DEMO_URL` is set so the normal local/CI lane never depends on the cloud.
 * The 90 s budget covers the whole first-load cold path: Static Web Apps boot, Container App
 * scale-from-zero, and SQL auto-pause wake. Every later step gets a generous timeout too.
 */

const LIVE_DEMO_URL = process.env.LIVE_DEMO_URL;
const COLD_BOOT_BUDGET_MS = 90_000;

test.skip(
  !LIVE_DEMO_URL,
  'Set LIVE_DEMO_URL=https://<deployment-host> to run the live demo smoke.',
);

function remainingColdBootMs(startedAt: number): number {
  return Math.max(5_000, COLD_BOOT_BUDGET_MS - (Date.now() - startedAt));
}

async function enterStage(page: Page): Promise<void> {
  await page.goto(LIVE_DEMO_URL as string, {
    waitUntil: 'domcontentloaded',
    timeout: COLD_BOOT_BUDGET_MS,
  });

  const pathname = new URL(page.url()).pathname.replace(/\/+$/, '');
  if (pathname.length === 0) {
    await page.getByRole('link', { name: 'Enter the stage' }).click({
      timeout: COLD_BOOT_BUDGET_MS,
    });
  }
}

test('cold boot reaches a room, then the first demo song plays with lyric pixels', async ({
  browser,
}) => {
  test.setTimeout(300_000);

  const stageContext = await browser.newContext();
  const phoneContext = await browser.newContext();
  const stage = await stageContext.newPage();
  const phone = await phoneContext.newPage();

  // Zero-egress probe: demo media must come from the SPA's static assets, never the API origin.
  // Match on the pathname so it holds when VITE_API_BASE_URL points at a different host.
  const demoMediaRequests: string[] = [];
  const apiMediaRequests: string[] = [];
  stage.on('request', (request) => {
    const pathname = new URL(request.url()).pathname;
    if (pathname.includes('/demo-tracks/')) {
      demoMediaRequests.push(pathname);
    } else if (/\/api\/songs\/[^/]+\/(instrumental|vocals|lyrics)(\/|$)/.test(pathname)) {
      apiMediaRequests.push(pathname);
    }
  });

  try {
    const startedAt = Date.now();
    await enterStage(stage);

    const stageMain = stage.locator('main.stage');
    await expect(stageMain).toBeVisible({ timeout: remainingColdBootMs(startedAt) });

    const codeElement = stage.locator('.stage-room-code');
    await expect(codeElement).toBeVisible({ timeout: remainingColdBootMs(startedAt) });
    const code = ((await codeElement.textContent()) ?? '').trim();
    expect(code).toMatch(/^[ABCDEFGHJKLMNPRSTUVWXYZ]{4}$/);

    // Interactive means the stage is room-backed and the audio gate can already be dismissed.
    await expect(
      stage.getByRole('button', { name: 'Click to Enable Stage Audio' }),
    ).toBeVisible({ timeout: remainingColdBootMs(startedAt) });
    expect(Date.now() - startedAt).toBeLessThanOrEqual(COLD_BOOT_BUDGET_MS);

    await stage.getByRole('button', { name: 'Click to Enable Stage Audio' }).click();

    const remoteUrl = new URL('/remote', stage.url());
    remoteUrl.searchParams.set('code', code);
    await phone.goto(remoteUrl.toString(), {
      waitUntil: 'domcontentloaded',
      timeout: 60_000,
    });

    await expect(phone.locator('#room-code')).toHaveValue(code, { timeout: 60_000 });
    await phone.locator('#display-name').fill('Live Smoke');
    await phone.getByRole('button', { name: 'Join room' }).click();
    await expect(phone.locator('.lobby-code')).toHaveText(code, { timeout: 60_000 });

    const firstAdd = phone
      .locator('.library-row')
      .first()
      .getByRole('button', { name: 'Add to queue' });
    await expect(firstAdd).toBeVisible({ timeout: 60_000 });
    await firstAdd.click();
    await expect(
      phone.locator('.library-row').first().getByRole('button', { name: /Added/ }),
    ).toBeVisible({ timeout: 60_000 });

    await phone.getByRole('button', { name: 'Start' }).click();

    await expect(stageMain).toHaveAttribute('data-room', 'true', { timeout: 60_000 });
    await expect(stageMain).toHaveAttribute('data-phase', 'playing', { timeout: 90_000 });

    // DoD: zero media egress through the API. Both stems and lyrics arrive from /demo-tracks/.
    await expect
      .poll(
        () => demoMediaRequests.some((pathname) => pathname.endsWith('/instrumental.opus')),
        { timeout: 60_000 },
      )
      .toBe(true);
    await expect
      .poll(
        () => demoMediaRequests.some((pathname) => pathname.endsWith('/lyrics.json')),
        { timeout: 60_000 },
      )
      .toBe(true);
    expect(apiMediaRequests).toEqual([]);

    // Reuse the canvas probe from canvas-pixels.spec.ts: visible lyric glyphs, not just a canvas.
    await expect
      .poll(
        () => stage.evaluate(() => window.__karaokayCanvas?.countNonBackgroundPixels() ?? 0),
        { timeout: 60_000 },
      )
      .toBeGreaterThan(500);

    await expect(phone.locator('.playback-state')).toContainText('Playing', {
      timeout: 90_000,
    });
  } finally {
    await phoneContext.close();
    await stageContext.close();
  }
});
