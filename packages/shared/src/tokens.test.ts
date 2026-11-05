import { describe, expect, it } from 'vitest';
import { contrastRatio } from './contrast.js';
import { colorTokens, type ColorToken } from './tokens.js';

const TEXT = 4.5;
const UI = 3;

/** [foreground, background, minimum ratio]. Add a row for every new pairing components use. */
const pairs: ReadonlyArray<readonly [ColorToken, ColorToken, number]> = [
  ['heading', 'page', TEXT],
  ['heading', 'surface', TEXT],
  ['text', 'page', TEXT],
  ['text', 'surface', TEXT],
  ['text', 'primary-subtle', TEXT],
  ['text-muted', 'page', TEXT],
  ['text-muted', 'surface', TEXT],
  ['accent-text', 'surface', TEXT],
  ['on-primary', 'primary', TEXT],
  ['on-primary', 'primary-hover', TEXT],
  ['on-accent', 'accent', TEXT],
  ['on-accent', 'accent-hover', TEXT],
  ['sidebar-text', 'sidebar', TEXT],
  ['sidebar-text', 'sidebar-active', TEXT],
  ['success', 'success-bg', TEXT],
  ['warning', 'warning-bg', TEXT],
  ['danger', 'danger-bg', TEXT],
  ['info', 'info-bg', TEXT],
  // Buttons must be visible against what they sit on.
  ['primary', 'surface', UI],
  ['primary', 'page', UI],
  ['accent', 'surface', UI],
  ['accent', 'page', UI],
  // WCAG 1.4.11: control outlines and focus indicators.
  ['control-border', 'surface', UI],
  ['control-border', 'page', UI],
  ['focus', 'surface', UI],
  ['focus', 'page', UI],
  ['focus', 'sidebar', UI],
];

describe('NFR-12 design token contrast', () => {
  for (const theme of ['light', 'dark'] as const) {
    it.each(pairs)(`NFR-12 ${theme}: %s on %s meets %d:1`, (fg, bg, min) => {
      expect(contrastRatio(colorTokens[fg][theme], colorTokens[bg][theme])).toBeGreaterThanOrEqual(min);
    });
  }

  it('NFR-12 brand orange stays decorative because it fails text contrast on white', () => {
    expect(contrastRatio(colorTokens['brand-orange'].light, '#FFFFFF')).toBeLessThan(TEXT);
  });
});
