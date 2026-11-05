import { defineConfig, devices } from '@playwright/test';

// Servers are never reused: a port held by another app would otherwise be tested by mistake.
export default defineConfig({
  testDir: './tests',
  forbidOnly: !!process.env['CI'],
  retries: 0,
  reporter: process.env['CI'] ? 'github' : 'list',
  use: { trace: 'retain-on-failure' },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: [
    {
      // Only /health is needed here, so the dependency addresses are placeholders nothing connects to.
      command: 'node ../apps/api/dist/main.js',
      url: 'http://localhost:3100/health',
      reuseExistingServer: false,
      env: {
        API_PORT: '3100',
        LOG_LEVEL: 'silent',
        DATABASE_URL: 'postgres://unused:unused@127.0.0.1:1/unused',
        REDIS_URL: 'redis://127.0.0.1:1',
        NATS_URL: 'nats://127.0.0.1:1',
        S3_ENDPOINT: 'http://127.0.0.1:1',
      },
    },
    {
      command: 'pnpm --filter @kavanii/web preview',
      url: 'http://localhost:5180',
      env: { VITE_API_ORIGIN: 'http://localhost:3100' },
      reuseExistingServer: false,
    },
    {
      command: 'pnpm --filter @kavanii/messenger exec vite --port 5181 --strictPort',
      url: 'http://localhost:5181',
      reuseExistingServer: false,
    },
  ],
});
