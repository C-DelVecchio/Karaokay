import { defineConfig, devices } from '@playwright/test';

/**
 * Live deployment lane (weekly GitHub Actions job). There is deliberately no `webServer`: the
 * target is the real Azure Static Web Apps URL plus its cross-origin Container App API.
 *
 * `LIVE_DEMO_URL` is also read by the spec for its explicit `page.goto`; when it is unset the
 * spec skips itself, so `npm run test:e2e:live` is safe to invoke anywhere.
 */
const baseURL = process.env.LIVE_DEMO_URL ?? 'http://127.0.0.1:4173';

export default defineConfig({
  testDir: './e2e',
  testMatch: /live-demo-smoke\.spec\.ts/,
  fullyParallel: false,
  forbidOnly: Boolean(process.env.CI),
  retries: 0,
  timeout: 300_000,
  reporter: process.env.CI
    ? [['github'], ['html', { open: 'never' }]]
    : 'list',
  use: {
    baseURL,
    trace: 'on-first-retry',
    launchOptions: {
      args: [
        '--mute-audio',
        '--autoplay-policy=user-gesture-required',
        '--use-fake-device-for-media-stream',
        '--use-fake-ui-for-media-stream',
      ],
    },
  },
  projects: [
    {
      name: 'chromium',
      use: { ...devices['Desktop Chrome'] },
    },
  ],
});
