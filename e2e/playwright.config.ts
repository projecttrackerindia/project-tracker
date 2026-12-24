import { defineConfig, devices } from '@playwright/test'

// The tests count days like the app does: in India. GitHub's machines are on UTC, which is still yesterday until 5:30.
process.env.TZ = 'Asia/Kolkata'

// End-to-end tests: the real API (own database, port 5081) and the real web app (port 5174), driven in Chrome.
const DB = process.env.E2E_DATABASE ?? 'Host=localhost;Port=5432;Database=project_tracker_e2e;Username=postgres;Password=postgres'
const chrome = process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {}

export default defineConfig({
  testDir: './tests',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'report' }]],
  use: {
    baseURL: process.env.APP_URL ?? 'http://localhost:5174', // servers on other ports: set API_URL, APP_URL and E2E_DATABASE
    timezoneId: 'Asia/Kolkata', // like the people who use it; GitHub's machines are on UTC
    trace: 'retain-on-failure',
    contextOptions: { reducedMotion: 'reduce' }, // colours are checked on the finished page, not halfway through a fade
    actionTimeout: 15_000,
    navigationTimeout: 20_000,
    screenshot: 'only-on-failure',
    launchOptions: { ...chrome, args: ['--no-sandbox'] },
  },
  projects: [
    { name: 'desktop', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } }, testIgnore: /phone\.spec/ },
    { name: 'phone', use: { ...devices['Pixel 7'], browserName: 'chromium' }, testMatch: /phone\.spec/ },
  ],
  webServer: process.env.APP_URL ? undefined : [
    { command: 'node tests/fake-claude.mjs', url: 'http://localhost:5082/', reuseExistingServer: !process.env.CI },
    { command: 'node tests/fake-google.mjs', url: 'http://localhost:5083/', reuseExistingServer: !process.env.CI },
    {
      command: 'dotnet run --project ../backend/src/ProjectTracker.Api --no-launch-profile',
      url: 'http://localhost:5081/health',
      timeout: 180_000,
      reuseExistingServer: !process.env.CI,
      env: {
        ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: 'http://localhost:5081',
        ConnectionStrings__Default: DB, Database__AutoMigrate: 'true', Workers__Enabled: 'false',
        App__PublicUrl: 'http://localhost:5174', App__AllowedOrigins: 'http://localhost:5174',
        Auth__RateLimitPerMinute: '10000', Auth__SessionRateLimitPerMinute: '10000', Auth__CodesPerWindow: '10000', Platform__Admins: 'boss@e2e.test',
        // The assistant talks to tests/fake-claude.mjs, never to the real API.
        Google__ClientId: 'test', Google__ClientSecret: 'test', Google__AuthBase: 'http://localhost:5083', Google__TokenBase: 'http://localhost:5083', Google__MeetBase: 'http://localhost:5083', // tests/fake-google.mjs
        Push__Project: 'test', Push__AppId: '1:2:android:3', Push__ApiKey: 'k', Push__Sender: '2', Push__Url: 'http://localhost:5083', Files__MetadataUrl: 'http://localhost:5083', // notifications for the Android app
        Ai__AnthropicApiKey: 'test-key', Ai__BaseUrl: 'http://localhost:5082', RateLimits__RequestsPerMinute: '20000', RateLimits__AiPerMinute: '1000', RateLimits__HeavyPerMinute: '1000', RateLimits__ChatPerMinute: '2000',
      },
    },
    {
      command: 'npx vite --port 5174 --strictPort',
      cwd: '../app',
      url: 'http://localhost:5174',
      timeout: 120_000,
      reuseExistingServer: !process.env.CI,
      env: { API_URL: 'http://localhost:5081' },
    },
  ],
})
