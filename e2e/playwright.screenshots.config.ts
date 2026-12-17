import { defineConfig, devices } from '@playwright/test'

/** README screenshots only (see screenshots/capture.spec.ts); needs a freshly seeded stack. */
export default defineConfig({
  testDir: './screenshots',
  workers: 1,
  timeout: 120_000,
  expect: { timeout: 15_000 },
  reporter: [['list']],
  use: {
    ...devices['Desktop Chrome'],
    baseURL: process.env.BASE_URL ?? 'http://localhost:8080',
    locale: 'en-GB',
    timezoneId: 'Europe/Warsaw',
    deviceScaleFactor: 1,
  },
})
