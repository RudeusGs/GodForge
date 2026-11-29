import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vitest/config'
import vue from '@vitejs/plugin-vue'

// https://vite.dev/config/
export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url))
    }
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    // The default 5s per-test budget is too tight for the heavier view specs
    // (Dependency Canvas, router bootstrap) once the suite runs in parallel on a
    // loaded machine. The specs themselves are fast in isolation (~0.3s each),
    // so the failures under load are timeout flakes rather than real defects.
    testTimeout: 15000,
    hookTimeout: 15000
  }
})
