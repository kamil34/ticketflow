import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// In dev, proxy API + SignalR to the .NET API so the browser sees a single origin (same as nginx in Docker).
const apiUrl = process.env.API_URL ?? 'http://localhost:5080'

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': apiUrl,
      '/hubs': { target: apiUrl, ws: true },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
    unstubGlobals: true,
  },
})
