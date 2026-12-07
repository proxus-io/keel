import { resolve } from 'node:path'
import babel from '@rolldown/plugin-babel'
import react, { reactCompilerPreset } from '@vitejs/plugin-react'
import { defaultClientConditions, defaultServerConditions } from 'vite'
import { defineConfig } from 'vitest/config'

const repo = resolve(import.meta.dirname, '../../..')

// The demo center reads feature.json catalogs and the demo sources (C#, TSX) straight from the repository at build time
// (import.meta.glob with ?raw), so the code shown is the code that runs: the dev server must be allowed to serve the repo root.
export default defineConfig({
  plugins: [react(), babel({ presets: [reactCompilerPreset()] })],
  resolve: { conditions: ['source', ...defaultClientConditions] },
  ssr: { resolve: { conditions: ['source', ...defaultServerConditions], externalConditions: ['source'] } },
  server: { port: 5174, strictPort: true, fs: { allow: [repo] } },
  preview: { port: 5174, strictPort: true },
  build: {
    sourcemap: false,
    chunkSizeWarningLimit: 1000,
    manifest: true,
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            { name: 'react', test: /node_modules[\\/](react|react-dom|scheduler)[\\/]/ },
            // Dates and charts apart from core: the core chunk stays below the warning limit.
            { name: 'mantine-extras', test: /node_modules[\\/]@mantine[\\/](dates|charts)[\\/]/, priority: 1 },
            { name: 'mantine', test: /node_modules[\\/]@mantine[\\/](core|hooks|notifications|spotlight)[\\/]/ },
            { name: 'charts', test: /node_modules[\\/](recharts|d3-[^\\/]+|victory-vendor|es-toolkit|immer|redux|@reduxjs|reselect)[\\/]/ },
            { name: 'tanstack', test: /node_modules[\\/]@tanstack[\\/]/ },
            // dayjs locales stay separate chunks (loaded on demand by the formatting locale).
            { name: 'forms', test: /node_modules[\\/](zod|react-hook-form|@hookform|dayjs)[\\/](?!locale[\\/])/ },
          ],
        },
      },
    },
  },
  test: {
    environment: 'node',
    include: ['tests/unit/**/*.test.ts'],
  },
})
