import { describe, expect, it, vi } from 'vitest';
import { readFileSync } from 'node:fs';
import type { LyricsDocument } from '../lyrics';
import { CanvasLyricsRenderer, STAGE_USABLE_WIDTH } from './CanvasLyricsRenderer';
import { flattenLines } from './decisions';
import { layoutLines } from './layout';

const SONG_IDS = [
  'synth-twinkle-variations',
  'synth-spoken-telegram',
  'synth-countdown-canyon',
] as const;

function loadLyrics(songId: string): LyricsDocument {
  return JSON.parse(
    readFileSync(new URL(`../../../../public/demo-tracks/${songId}/lyrics.json`, import.meta.url), 'utf8'),
  ) as LyricsDocument;
}

function createContextStub() {
  const context = {
    font: '',
    textBaseline: '',
    fillStyle: '',
    strokeStyle: '',
    lineWidth: 0,
    globalAlpha: 1,
    setTransform: vi.fn(),
    clearRect: vi.fn(),
    save: vi.fn(),
    restore: vi.fn(),
    beginPath: vi.fn(),
    rect: vi.fn(),
    clip: vi.fn(),
    fillText: vi.fn(),
    arc: vi.fn(),
    stroke: vi.fn(),
    fill: vi.fn(),
    translate: vi.fn(),
    scale: vi.fn(),
    measureText: vi.fn((text: string) => ({
      width: text.length * 22,
      actualBoundingBoxAscent: 34,
    })),
    getImageData: vi.fn(() => ({ data: new Uint8ClampedArray([12, 34, 56, 255]) })),
  };

  return context;
}

describe('CanvasLyricsRenderer', () => {
  it('never calls measureText during render after load', () => {
    const context = createContextStub();
    const measureContext = createContextStub();
    const canvas = {
      width: 0,
      height: 0,
      getContext: () => context,
    } as unknown as HTMLCanvasElement;

    const renderer = new CanvasLyricsRenderer(canvas, {
      context: context as unknown as CanvasRenderingContext2D,
      measureContext: measureContext as unknown as CanvasRenderingContext2D,
    });
    const lyrics = loadLyrics('synth-countdown-canyon');

    renderer.load(lyrics);
    expect(measureContext.measureText).toHaveBeenCalled();

    measureContext.measureText.mockClear();

    for (const tMs of [0, 250, 500, 1000, 1500, 2000, 14000, 16000, 31000, 39000]) {
      renderer.render(tMs);
    }

    expect(measureContext.measureText).toHaveBeenCalledTimes(0);
    expect(context.fillText).toHaveBeenCalled();
  });

  it('samples logical pixels through the device-pixel transform', () => {
    const context = createContextStub();
    const measureContext = createContextStub();
    const canvas = {
      width: 0,
      height: 0,
      getContext: () => context,
    } as unknown as HTMLCanvasElement;

    const renderer = new CanvasLyricsRenderer(canvas, {
      context: context as unknown as CanvasRenderingContext2D,
      measureContext: measureContext as unknown as CanvasRenderingContext2D,
    });
    renderer.load(loadLyrics('synth-twinkle-variations'));

    expect(renderer.samplePixel(10, 20)).toEqual([12, 34, 56, 255]);
    expect(context.getImageData).toHaveBeenCalledWith(10, 20, 1, 1);
  });

  it('lays every committed lyric row inside the stage usable width', () => {
    // Same glyph model as the stub contexts, with the slightly wider italic advance the renderer
    // uses for talky syllables, so the derivation is exercised at the real geometry:
    // 1120px usable / 48px em.
    const measure = (text: string, syllable?: { talky?: boolean }): number =>
      text.length * (syllable?.talky ? 23 : 22);

    for (const songId of SONG_IDS) {
      const result = layoutLines(
        flattenLines(loadLyrics(songId)),
        measure,
        48,
        STAGE_USABLE_WIDTH / 48,
      );

      expect(result.maxWidth).toBeCloseTo(STAGE_USABLE_WIDTH, 6);
      expect(result.rows.length).toBeGreaterThan(0);
      for (const row of result.rows) {
        expect(row.width).toBeLessThanOrEqual(result.maxWidth);
      }
    }
  });

  it('draws talky syllables in italics while pitched syllables stay upright', () => {
    const context = createContextStub();
    const measureContext = createContextStub();
    const canvas = {
      width: 0,
      height: 0,
      getContext: () => context,
    } as unknown as HTMLCanvasElement;

    const fontsByText = new Map<string, Set<string>>();
    context.fillText.mockImplementation(function (this: { font: string }, text: string) {
      const fonts = fontsByText.get(text) ?? new Set<string>();
      fonts.add(this.font);
      fontsByText.set(text, fonts);
    });

    const renderer = new CanvasLyricsRenderer(canvas, {
      context: context as unknown as CanvasRenderingContext2D,
      measureContext: measureContext as unknown as CanvasRenderingContext2D,
    });
    renderer.load(loadLyrics('synth-spoken-telegram'));

    // At 3s the talky intro line ("at ten tion") is still the active row; by 13s the first
    // pitched line ("Please lis ten...") is active.
    renderer.render(3_000);
    const talkyFonts = [...(fontsByText.get('tion') ?? [])];
    expect(talkyFonts.length).toBeGreaterThan(0);
    expect(talkyFonts.every((font) => font.includes('italic'))).toBe(true);

    renderer.render(13_000);
    const pitchedFonts = [...(fontsByText.get('Please') ?? [])];
    expect(pitchedFonts.length).toBeGreaterThan(0);
    expect(pitchedFonts.every((font) => !font.includes('italic'))).toBe(true);
  });

  it('measures each syllable with the same font it will be drawn with', () => {
    const context = createContextStub();
    const measureContext = createContextStub();
    const canvas = {
      width: 0,
      height: 0,
      getContext: () => context,
    } as unknown as HTMLCanvasElement;

    const fontsByText = new Map<string, Set<string>>();
    measureContext.measureText.mockImplementation(function (this: { font: string }, text: string) {
      const fonts = fontsByText.get(text) ?? new Set<string>();
      fonts.add(this.font);
      fontsByText.set(text, fonts);
      return { width: text.length * 22, actualBoundingBoxAscent: 34 };
    });

    const renderer = new CanvasLyricsRenderer(canvas, {
      context: context as unknown as CanvasRenderingContext2D,
      measureContext: measureContext as unknown as CanvasRenderingContext2D,
    });
    renderer.load(loadLyrics('synth-spoken-telegram'));

    // 'tion' only occurs in the talky intro; 'Please' only in the first pitched line.
    const talkyFonts = [...(fontsByText.get('tion') ?? [])];
    expect(talkyFonts.length).toBeGreaterThan(0);
    expect(talkyFonts.every((font) => font.includes('italic'))).toBe(true);

    const pitchedFonts = [...(fontsByText.get('Please') ?? [])];
    expect(pitchedFonts.length).toBeGreaterThan(0);
    expect(pitchedFonts.every((font) => !font.includes('italic'))).toBe(true);
  });
});
