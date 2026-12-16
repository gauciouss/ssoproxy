import { defineConfig, devices } from '@playwright/test';

export default defineConfig({
  testDir: './e2e/specs',
  globalSetup: './e2e/global-setup.ts',
  fullyParallel: true,
  retries: 0,
  timeout: 30_000,
  reporter: [
    ['list'],
    ['html', { open: 'never' }],
  ],
  use: {
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
    ignoreHTTPSErrors: true,
  },
  projects: [
    {
      name: 'parallel-chromium',
      testMatch: /parallel\/.*\.spec\.ts/,
      use: { ...devices['Desktop Chrome'] },
    },
    {
      name: 'serial-revoke',
      testMatch: /serial\/07-cross-system-revoke\.spec\.ts/,
      dependencies: ['parallel-chromium'],
      fullyParallel: false,
      use: { ...devices['Desktop Chrome'] },
    },
    {
      name: 'serial-crud',
      testMatch: /serial\/08-mgr-stateful-crud\.spec\.ts/,
      dependencies: ['serial-revoke'],
      fullyParallel: false,
      use: { ...devices['Desktop Chrome'] },
    },
    {
      name: 'webview-mobile',
      testMatch: /parallel\/(01-sso-login-captcha|03-etreasury-flow)\.spec\.ts/,
      use: { ...devices['Pixel 5'] },
    },
    {
      name: 'slow-expiry',
      testMatch: /slow\/.*\.spec\.ts/,
      timeout: 120_000,
      fullyParallel: false,
      use: { ...devices['Desktop Chrome'] },
    },
  ],
});
