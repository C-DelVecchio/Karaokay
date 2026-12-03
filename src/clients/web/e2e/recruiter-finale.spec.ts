import { expect, test, type Page } from '@playwright/test';
import { differingByteRatio, setRangeValue } from './helpers';

/**
 * Slice 8 recruiter journey, on the hermetic default lane (API on 127.0.0.1:5255, synthetic songs
 * only): open a room-backed stage, join from an emulated phone, enqueue two demo songs, start, and
 * watch the authority run Countdown → Playing → SongEnded → auto-start the next song while the
 * sweep-fill canvas and guide-vocal slider stay live.
 *
 * The phase log is recorded by a MutationObserver installed before Start: the `SongEnded` phase is
 * a short local transition (the server advances immediately), so polling `data-phase` could miss
 * it. Song ids distinguish the first play from the automatic second start.
 */

interface PhaseEntry {
  phase: string;
  queueItemId: string | null;
}

async function createRoomAndJoinPhone(stage: Page, phone: Page): Promise<string> {
  await stage.goto('/stage');
  const codeElement = stage.locator('.stage-room-code');
  await expect(codeElement).toBeVisible({ timeout: 15_000 });
  const code = ((await codeElement.textContent()) ?? '').trim();
  expect(code).toMatch(/^[ABCDEFGHJKLMNPRSTUVWXYZ]{4}$/);

  await stage.getByRole('button', { name: 'Click to Enable Stage Audio' }).click();

  await phone.goto(`/remote?code=${code}`);
  await expect(phone.locator('#room-code')).toHaveValue(code);
  await phone.locator('#display-name').fill('Recruiter');
  await phone.getByRole('button', { name: 'Join room' }).click();
  await expect(phone.locator('.lobby-code')).toHaveText(code);

  return code;
}

async function enqueue(page: Page, title: string): Promise<void> {
  const row = page.locator('.library-row', { hasText: title });
  await row.getByRole('button', { name: 'Add to queue' }).click();
  await expect(row.getByRole('button', { name: /Added/ })).toBeVisible({ timeout: 10_000 });
}

async function installPhaseLog(page: Page): Promise<void> {
  await page.evaluate(() => {
    const stageElement = document.querySelector('main.stage');
    if (!stageElement) {
      throw new Error('stage element not found');
    }

    const entries: PhaseEntry[] = [];
    const record = () => {
      const phase = stageElement.getAttribute('data-phase') ?? '';
      const queueItemId = stageElement.getAttribute('data-queue-item-id');
      const previous = entries[entries.length - 1];
      if (!previous || previous.phase !== phase || previous.queueItemId !== queueItemId) {
        entries.push({ phase, queueItemId });
      }
    };

    record();
    const observer = new MutationObserver(record);
    observer.observe(stageElement, {
      attributes: true,
      attributeFilter: ['data-phase', 'data-queue-item-id'],
    });

    window.__recruiterPhaseLog = entries;
    window.__recruiterPhaseObserver = observer;
  });
}

async function phaseLog(page: Page): Promise<PhaseEntry[]> {
  return page.evaluate(() => (window.__recruiterPhaseLog ?? []).map((entry) => ({ ...entry })));
}

async function waitForPhaseLog(
  page: Page,
  predicate: (entries: PhaseEntry[]) => boolean,
  timeout = 90_000,
): Promise<PhaseEntry[]> {
  let latest: PhaseEntry[] = [];
  await expect
    .poll(async () => {
      latest = await phaseLog(page);
      return predicate(latest);
    }, { timeout })
    .toBe(true);
  return latest;
}

/** Asserts the canvas paints lyric glyphs and changes over time (sweep-fill is visible motion). */
async function expectCanvasSweep(page: Page): Promise<void> {
  const canvas = page.locator('#stage-canvas');
  await expect(canvas).toBeVisible();

  await expect
    .poll(
      () => page.evaluate(() => window.__karaokayCanvas?.countNonBackgroundPixels() ?? 0),
      { timeout: 15_000 },
    )
    .toBeGreaterThan(500);

  let previous = await canvas.screenshot();
  await expect
    .poll(async () => {
      await page.waitForTimeout(400);
      const next = await canvas.screenshot();
      const changed = differingByteRatio(previous, next);
      previous = next;
      return changed;
    }, { timeout: 15_000 })
    .toBeGreaterThan(0.01);
}

test('recruiter journey: join, enqueue two songs, and auto-advance through SongEnded', async ({
  browser,
}) => {
  test.setTimeout(150_000);

  const stageContext = await browser.newContext();
  const phoneContext = await browser.newContext();
  const stage = await stageContext.newPage();
  const phone = await phoneContext.newPage();

  try {
    await createRoomAndJoinPhone(stage, phone);
    const stageMain = stage.locator('main.stage');

    await enqueue(phone, 'Twinkle Variations');
    await enqueue(phone, 'Countdown Canyon');
    await expect(phone.getByRole('tab', { name: 'Queue (2)' })).toBeVisible({ timeout: 10_000 });

    await installPhaseLog(stage);
    await phone.getByRole('button', { name: 'Start' }).click();

    // Countdown → Playing (authority-owned count-in).
    await expect(stageMain).toHaveAttribute('data-room', 'true', { timeout: 15_000 });
    await waitForPhaseLog(stage, (entries) => entries.some((entry) => entry.phase === 'countdown'));
    const firstPlaying = await waitForPhaseLog(
      stage,
      (entries) => entries.some((entry) => entry.phase === 'playing'),
      20_000,
    );
    const firstSongId = firstPlaying.find((entry) => entry.phase === 'playing')?.queueItemId;
    expect(firstSongId).toBeTruthy();
    await expect(stageMain.locator('.stage-header .stage-now-playing'))
      .toContainText('Twinkle Variations');
    await expect(phone.locator('.playback-state')).toContainText('Playing');

    // Sweep-fill canvas is live during the first song.
    await expectCanvasSweep(stage);

    // Guide-vocal slider is visibly live (mirrors gain-slider.spec.ts).
    const slider = stage.locator('#guide-vocals');
    await expect(slider).toBeVisible();
    await expect(slider).toHaveValue('0.6');
    await setRangeValue(stage, '#guide-vocals', '1');
    await expect(slider).toHaveValue('1');
    await expect.poll(
      () => stage.evaluate(() => window.__karaokayAudio?.gains().guide ?? -1),
      { timeout: 5_000 },
    ).toBeCloseTo(1, 5);
    await setRangeValue(stage, '#guide-vocals', '0.6');
    await expect.poll(
      () => stage.evaluate(() => window.__karaokayAudio?.gains().guide ?? -1),
      { timeout: 5_000 },
    ).toBeCloseTo(0.6, 5);

    // Natural end → local SongEnded → the authority auto-starts the next queue item.
    const endedLog = await waitForPhaseLog(
      stage,
      (entries) => entries.some((entry) => entry.phase === 'ended'),
      90_000,
    );
    const endedIndex = endedLog.findIndex((entry) => entry.phase === 'ended');
    expect(endedIndex).toBeGreaterThan(-1);

    const autoStarted = await waitForPhaseLog(
      stage,
      (entries) => entries
        .slice(entries.findIndex((entry) => entry.phase === 'ended') + 1)
        .some((entry) => entry.phase === 'playing'),
      20_000,
    );
    const nextPlaying = autoStarted
      .slice(autoStarted.findIndex((entry) => entry.phase === 'ended') + 1)
      .find((entry) => entry.phase === 'playing');
    expect(nextPlaying).toBeTruthy();
    expect(nextPlaying?.queueItemId).toBeTruthy();
    expect(nextPlaying?.queueItemId).not.toBe(firstSongId);

    await expect(stageMain).toHaveAttribute('data-phase', 'playing', { timeout: 15_000 });
    await expect(stageMain.locator('.stage-header .stage-now-playing'))
      .toContainText('Countdown Canyon');
    await expect(phone.locator('.playback-state')).toContainText('Playing');

    // The whole journey converged on the server snapshot the phone also sees.
    await expect
      .poll(
        () => phone.locator('.queue-row').count(),
        { timeout: 10_000 },
      )
      .toBeGreaterThanOrEqual(2);
  } finally {
    await phoneContext.close();
    await stageContext.close();
  }
});

declare global {
  interface Window {
    __recruiterPhaseLog?: PhaseEntry[];
    __recruiterPhaseObserver?: MutationObserver;
  }
}
