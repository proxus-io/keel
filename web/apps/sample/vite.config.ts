import babel from '@rolldown/plugin-babel'
import react, { reactCompilerPreset } from '@vitejs/plugin-react'
import { defaultClientConditions, defaultServerConditions } from 'vite'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  // React Compiler via Babel (babel-plugin-react-compiler 1.0). The 'source' condition resolves @keel/react to its
  // TypeScript sources inside the workspace, so the app compiles the library with the same toolchain (and HMR works).
  plugins: [react(), babel({ presets: [reactCompilerPreset()] })],
  resolve: { conditions: ['source', ...defaultClientConditions] },
  ssr: { resolve: { conditions: ['source', ...defaultServerConditions], externalConditions: ['source'] } },
  server: { port: 5173, strictPort: true },
  preview: { port: 5173, strictPort: true },
  build: {
    sourcemap: true,
    // The Mantine vendor chunk (core + dates + charts, ~920 kB min / ~270 kB gzip) is the largest; app code stays small.
    chunkSizeWarningLimit: 1000,
    rolldownOptions: {
      output: {
        // Long-term-cacheable vendor chunks.
        codeSplitting: {
          groups: [
            { name: 'react', test: /node_modules[\\/](react|react-dom|scheduler)[\\/]/ },
            { name: 'mantine', test: /node_modules[\\/]@mantine[\\/]/ },
            { name: 'charts', test: /node_modules[\\/](recharts|d3-[^\\/]+|victory-vendor|es-toolkit|immer|redux|@reduxjs|reselect)[\\/]/ },
            { name: 'tanstack', test: /node_modules[\\/]@tanstack[\\/]/ },
            { name: 'forms', test: /node_modules[\\/](zod|react-hook-form|@hookform|dayjs)[\\/](?!locale[\\/])/ },
            // Dashboard chart engines load on demand (dynamic imports): never part of the eager vendor chunk.
            { name: 'echarts', test: /node_modules[\\/](echarts|zrender)[\\/]/, priority: 2 },
            { name: 'uplot', test: /node_modules[\\/]uplot[\\/]/, priority: 2 },
            // dayjs locales stay separate chunks (loaded on demand by the formatting locale).
            { name: 'vendor', test: /node_modules[\\/](?!dayjs[\\/]locale[\\/])/ },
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
