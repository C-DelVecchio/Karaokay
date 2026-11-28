import { describe, expect, it } from 'vitest';
import { STAGE_USABLE_WIDTH } from './CanvasLyricsRenderer';
import { layoutLines, type LayoutSourceLine } from './layout';

const measure = (text: string): number => text.length;

function line(...syllables: Array<[text: string, connectsToNext?: boolean, lineBreakAfter?: boolean]>): LayoutSourceLine {
  return {
    syllables: syllables.map(([text, connectsToNext = false, lineBreakAfter = false], index) => ({
      text,
      flatIndex: index,
      connectsToNext,
      lineBreakAfter,
    })),
  };
}

describe('layoutLines', () => {
  it('uses zero gap inside a connectsToNext chain', () => {
    const result = layoutLines([line(['aa', true], ['bb'])], measure, 10);

    expect(result.rows).toHaveLength(1);
    expect(result.rows[0].syllables[0].x).toBe(0);
    expect(result.rows[0].syllables[1].x).toBe(2);
    expect(result.rows[0].width).toBe(4);
  });

  it('uses 2ch after a chain end and 1ch between unconnected words', () => {
    const chain = layoutLines([line(['aa', true], ['bb'], ['cc'])], measure, 10);
    expect(chain.rows[0].syllables[2].x).toBe(6);

    const standalone = layoutLines([line(['aa'], ['bb'])], measure, 10);
    expect(standalone.rows[0].syllables[1].x).toBe(3);
  });

  it('wraps once adding a syllable would exceed MaxLineWidthEm', () => {
    const result = layoutLines(
      [line(['aaaaaaaaaa'], ['bbbbbbbbbb'], ['cccccccccc'], ['dddddddddd'], ['eeeeeeeeee'])],
      measure,
      10,
      5,
    );

    expect(result.rows).toHaveLength(2);
    expect(result.rows[0].syllables).toHaveLength(4);
    expect(result.rows[1].syllables).toHaveLength(1);
    expect(result.rows[1].syllables[0].x).toBe(0);
  });

  it('keeps every multi-syllable row within the derived stage threshold', () => {
    // The renderer wraps at STAGE_USABLE_WIDTH (1280 - 2 * 80 = 1120px) / 48px em ≈ 23.33em.
    const em = 48;
    const maxLineWidthEm = STAGE_USABLE_WIDTH / em;
    const longToken = 'a'.repeat(300);
    const tokens = Array.from({ length: 10 }, () => [longToken] as [string]);
    const result = layoutLines([line(...tokens)], measure, em, maxLineWidthEm);

    expect(result.maxWidth).toBeCloseTo(STAGE_USABLE_WIDTH, 6);
    expect(result.rows.length).toBeGreaterThan(1);
    expect(result.rows.some((row) => row.syllables.length > 1)).toBe(true);
    for (const row of result.rows) {
      expect(row.width).toBeLessThanOrEqual(result.maxWidth);
    }
  });

  it('gives a lone syllable wider than MaxLineWidthEm its own row and reports the overflow', () => {
    const result = layoutLines([line(['a'.repeat(2000)], ['bb'])], measure, 10, 5);

    expect(result.rows).toHaveLength(2);
    expect(result.rows[0].syllables.map((syllable) => syllable.text)).toEqual(['a'.repeat(2000)]);
    expect(result.rows[0].syllables[0].x).toBe(0);
    expect(result.rows[0].width).toBeGreaterThan(result.maxWidth);
    expect(result.rows[1].syllables.map((syllable) => syllable.text)).toEqual(['bb']);
  });

  it('honours lineBreakAfter as a forced break even when the row would fit', () => {
    const result = layoutLines([line(['aa', false, true], ['bb'])], measure, 10);

    expect(result.rows).toHaveLength(2);
    expect(result.rows[0].syllables.map((syllable) => syllable.text)).toEqual(['aa']);
    expect(result.rows[1].syllables.map((syllable) => syllable.text)).toEqual(['bb']);
  });

  it('starts every source line on a new row and tags its sourceLineIndex', () => {
    const result = layoutLines(
      [line(['aa', false, true]), line(['bb', false, true]), line(['cc'])],
      measure,
      10,
    );

    expect(result.rows.map((row) => row.sourceLineIndex)).toEqual([0, 1, 2]);
  });
});
