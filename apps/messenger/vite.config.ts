import { defineConfig } from 'vitest/config';

// One script a host website can embed. Styles are inlined into it, and live inside a shadow root.
export default defineConfig({
  oxc: { jsx: { runtime: 'automatic', importSource: 'preact' } },
  define: { 'process.env.NODE_ENV': JSON.stringify('production') },
  build: {
    lib: {
      entry: 'src/main.tsx',
      formats: ['iife'],
      name: 'KavaniiMessenger',
      fileName: () => 'kavanii-messenger.js',
    },
  },
  test: { include: ['test/**/*.test.ts'] },
});
