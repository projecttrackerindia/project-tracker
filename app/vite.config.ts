import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// In development the API runs on :5080 (override with API_URL); the app calls it through this proxy so cookies stay first-party.
const api = process.env.API_URL ?? 'http://localhost:5080'
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': api,
      '/hubs': { target: api, ws: true },
    },
  },
  build: { sourcemap: false },
})
