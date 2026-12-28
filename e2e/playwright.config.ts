import { defineConfig } from '@playwright/test';

const baseURL = process.env.E2E_FRONTEND_URL;
if (!baseURL) {
  throw new Error('E2E_FRONTEND_URL is required; run `node e2e/scripts/run-e2e.mjs`.');
}

export default defineConfig({
  testDir: './tests',
  fullyParallel: false,
  workers: 1,
  timeout: 45_000,
  expect: { timeout: 10_000 },
  use: {
    baseURL,
    channel: 'chromium',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  reporter: [['line']],
});
