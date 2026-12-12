import { defineConfig, devices } from '@playwright/test'

// Browser E2E of the real built SPA. The API layer is mocked per-test at the browser (page.route),
// so these complement the backend integration tests (which exercise the real server pipeline).
// E2E_PORT lets two worktrees run the suite at once: with a shared port, a local run reuses
// whatever preview server is already listening there and tests the other worktree's build.
const PORT = Number(process.env.E2E_PORT) || 4173
const baseURL = `http://localhost:${PORT}`

export default defineConfig({
  testDir: './e2e',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL,
    trace: 'on-first-retry',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  // Build the SPA and serve it with Vite preview for the duration of the run.
  webServer: {
    command: `npm run build && npm run preview -- --port ${PORT} --strictPort`,
    url: baseURL,
    reuseExistingServer: !process.env.CI,
    timeout: 180_000,
  },
})
