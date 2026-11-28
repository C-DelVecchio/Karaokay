import { expect, test } from '@playwright/test';
import { startSong } from './helpers';

/**
 * A local (rendered-canvas) song must occupy the stage viewport like the YouTube surface does.
 * The canvas box is the largest 16:9 rectangle that fits the viewport: on a 16:9 viewport it
 * covers the whole viewport, on a taller viewport it keeps full width and letterboxes above and
 * below instead of stretching the bitmap.
 */
test('local stage canvas fills the viewport without distorting the 16:9 bitmap', async ({ page }) => {
  await startSong(page, /Twinkle Variations/);

  const stage = page.locator('main.stage');
  const canvas = page.locator('#stage-canvas');
  await expect(canvas).toBeVisible();

  const readBox = () => canvas.evaluate((element) => {
    const rect = element.getBoundingClientRect();
    const bitmap = element as HTMLCanvasElement;
    return {
      x: rect.x,
      y: rect.y,
      width: rect.width,
      height: rect.height,
      bitmapWidth: bitmap.width,
      bitmapHeight: bitmap.height,
      devicePixelRatio: window.devicePixelRatio || 1,
    };
  });

  const viewport = page.viewportSize();
  expect(viewport).not.toBeNull();

  // 16:9 viewport (Playwright's default): no letterboxing at all, the box is the viewport.
  const wide = await readBox();
  expect(wide.x).toBeCloseTo(0, 0);
  expect(wide.y).toBeCloseTo(0, 0);
  expect(wide.width).toBeCloseTo(viewport?.width ?? 0, 0);
  expect(wide.height).toBeCloseTo(viewport?.height ?? 0, 0);

  // The CSS box fills the viewport but the drawing buffer keeps its authored aspect ratio.
  expect(wide.bitmapWidth / wide.bitmapHeight).toBeCloseTo(1280 / 720, 5);

  // Taller viewport: full width, 16:9 height, symmetrically letterboxed, never stretched.
  await page.setViewportSize({ width: 1600, height: 1200 });
  await expect.poll(async () => (await readBox()).width).toBeCloseTo(1600, 0);

  const tall = await readBox();
  expect(tall.width).toBeCloseTo(1600, 0);
  expect(tall.height).toBeCloseTo(900, 0);
  expect(tall.x).toBeCloseTo(0, 0);
  expect(tall.y).toBeCloseTo(150, 0);
  expect(tall.width / tall.height).toBeCloseTo(16 / 9, 5);
  expect(tall.bitmapWidth / tall.bitmapHeight).toBeCloseTo(1280 / 720, 5);

  // The stage itself is full-bleed (no `main` gutter) and stays at least viewport tall.
  const stageBox = await stage.evaluate((element) => {
    const rect = element.getBoundingClientRect();
    return { width: rect.width, height: rect.height };
  });
  expect(stageBox.width).toBeCloseTo(1600, 0);
  expect(stageBox.height).toBeGreaterThanOrEqual(1200 - 1);
});
