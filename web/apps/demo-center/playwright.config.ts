import { resolve } from 'node:path'
import { defineConfig, devices } from '@playwright/test'

const repo = resolve(import.meta.dirname, '../../..')

/**
 * Demo Center e2e against the local demo stack (scripts/demo-stack.sh up): DemoCenter.Host on :5090 (Development, keel_demo) and
 * Vite on :5174 (ports distinct from the sample's :5080/:5173). Running servers are reused. Specs never change seeded counts
 * they assert on; DEMO_RESET=1 re-seeds a fresh keel_demo first (scripts/demo-stack.sh reset).
 */
export default defineConfig({
  testDir: './tests/e2e',
  globalSetup: './tests/e2e/global-setup.ts',
  timeout: 90_000,
  expect: { timeout: 20_000 },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: [['list']],
  outputDir: 'test-results',
  use: {
    baseURL: 'http://localhost:5174',
    viewport: { width: 1440, height: 1000 },
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 1000 } } }],
  webServer: [
    {
      command: `dotnet run --project "${resolve(repo, 'samples/DemoCenter.Host')}" --no-launch-profile`,
      url: 'http://localhost:5090/health',
      env: { ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: 'http://localhost:5090' },
      reuseExistingServer: true,
      timeout: 240_000,
    },
    { command: 'npm run dev', url: 'http://localhost:5174', reuseExistingServer: true, timeout: 60_000 },
  ],
})
