import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// In development the API runs on :5080; the app calls it through this proxy so cookies stay first-party.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5080',
      '/hubs': { target: 'http://localhost:5080', ws: true },
    },
  },
  build: { sourcemap: false },
})
