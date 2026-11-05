import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { gzipSync } from 'node:zlib';
import { describe, expect, it } from 'vitest';

const BUDGET_BYTES = 100 * 1024;

describe('messenger size budget', () => {
  it('NFR-06 the widget script is under 100 KB gzipped', () => {
    const script = readFileSync(join(import.meta.dirname, '..', 'dist', 'kavanii-messenger.js'));
    expect(gzipSync(script).byteLength).toBeLessThan(BUDGET_BYTES);
  });
});
