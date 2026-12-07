import { resolve } from 'node:path'
import { defineConfig, devices } from '@playwright/test'

const repo = resolve(import.meta.dirname, '../../..')

/**
 * E2E against the real local stack (deploy/docker-compose.yml, seeded by scripts/dev-stack.sh): the JIT host on :5080
 * (Development) and Vite on :5173. Running servers are reused. Logins go through the Keycloak login page.
 */
export default defineConfig({
  testDir: './tests/e2e',
  timeout: 90_000,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: [['list']],
  outputDir: 'test-results',
  use: {
    baseURL: 'http://localhost:5173',
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } }],
  webServer: [
    {
      command: `dotnet run --project "${resolve(repo, 'samples/Sample.Host')}" --no-launch-profile`,
      url: 'http://localhost:5080/health',
      env: { ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: 'http://localhost:5080' },
      reuseExistingServer: true,
      timeout: 240_000,
    },
    {
      command: 'npm run dev',
      url: 'http://localhost:5173',
      reuseExistingServer: true,
      timeout: 60_000,
    },
  ],
})
