import { expect, type Page } from '@playwright/test';

/**
 * Stage specs in this module exercise the local demo surface only. The lane disables the API's
 * rooms-create limiter (`playwright.config.ts`), but answering `POST /api/rooms` with 503 is kept
 * deliberately for hermeticity: these specs need no live hub, queue, or room state, which keeps
 * their decode/timing assertions deterministic. Room-backed coverage lives in rooms.spec.ts,
 * playback-authority.spec.ts, and the YouTube specs (five real room creations per clean run).
 */
export async function gotoStage(page: Page): Promise<void> {
  await page.route('**/api/rooms', async (route) => {
    if (route.request().method() !== 'POST') {
      await route.continue();
      return;
    }

    await route.fulfill({
      status: 503,
      contentType: 'application/problem+json',
      body: JSON.stringify({ title: 'Room creation disabled for local stage specs', status: 503 }),
    });
  });

  await page.goto('/stage');
  await expect(page.locator('.stage')).toHaveAttribute('data-phase', 'picking');
}

export async function unlockStage(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Click to Enable Stage Audio' }).click();
}

export async function startSong(page: Page, title: RegExp): Promise<void> {
  await gotoStage(page);
  await unlockStage(page);
  await page.getByRole('button', { name: title }).click();
  await expect(page.locator('.stage')).toHaveAttribute('data-phase', 'playing', {
    timeout: 15_000,
  });
}

export async function setTestClock(page: Page, tMs: number): Promise<void> {
  await page.evaluate((value) => window.__karaokayTestClock?.set(value), tMs);
  await waitForFrames(page, 2);
}

export async function waitForFrames(page: Page, frameCount: number): Promise<void> {
  await page.evaluate((count) => new Promise<void>((resolve) => {
    let remaining = count;
    const tick = () => {
      remaining -= 1;
      if (remaining <= 0) {
        resolve();
        return;
      }
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  }), frameCount);
}

export async function waitForStableCanvas(page: Page): Promise<void> {
  await waitForFrames(page, 2);
  await page.waitForTimeout(50);
}

export async function audioLog(page: Page): Promise<string[]> {
  return page.evaluate(() => [...(window.__karaokayAudioLog ?? [])]);
}

export async function setRangeValue(page: Page, selector: string, value: string): Promise<void> {
  await page.locator(selector).evaluate((element, nextValue) => {
    const input = element as HTMLInputElement;
    const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
    setter?.call(input, nextValue);
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  }, value);
}

/** Fraction of differing bytes; 1 when the encoded screenshots have different lengths. */
export function differingByteRatio(left: Uint8Array, right: Uint8Array): number {
  if (left.length !== right.length) {
    return 1;
  }

  let differing = 0;
  for (let index = 0; index < left.length; index++) {
    if (left[index] !== right[index]) {
      differing++;
    }
  }

  return differing / left.length;
}
