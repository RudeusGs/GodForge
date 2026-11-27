import { defineConfig, devices } from '@playwright/test';

export default defineConfig({
  testDir: './tests',
  testMatch: '**/*.demo.spec.ts',
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 120_000,
  reporter: 'list',
  use: {
    baseURL: 'http://127.0.0.1:15175',
    acceptDownloads: true,
    contextOptions: { reducedMotion: 'reduce' },
    trace: 'off',
    screenshot: 'only-on-failure',
  },
  webServer: {
    command: 'npm --prefix ../GodForge-FE run dev -- --host 127.0.0.1 --port 15175 --strictPort',
    url: 'http://127.0.0.1:15175',
    reuseExistingServer: false,
    env: { VITE_API_BASE_URL: 'http://127.0.0.1:15072/api/v1' },
  },
  projects: [{ name: 'chromium-demo', use: { ...devices['Desktop Chrome'] } }],
});
