import { copyFileSync, mkdirSync } from 'node:fs'
import { dirname } from 'node:path'
import babel from '@rolldown/plugin-babel'
import react, { reactCompilerPreset } from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// Library build: ES module + React Compiler; every runtime dependency stays external (peer dependencies of the app).
// keel.css is the entry; it @imports the feature style files, shipped next to it.
const CSS_FILES = ['keel.css', 'keel.kanban.css', 'keel.alarms.css', 'keel.graph.css', 'dashboards/keel.dashboards.css', 'dashboards/keel.dashboards.widgets.css']

const external = /^(react|react-dom|react\/.*|@mantine\/.*|@tanstack\/.*|react-hook-form|@hookform\/.*|zod|zod\/.*|dayjs|dayjs\/.*|recharts|uplot|echarts|echarts\/.*|react-grid-layout|react-grid-layout\/.*|@tabler\/.*|@xyflow\/.*)$/

export default defineConfig({
  plugins: [
    react(),
    babel({ presets: [reactCompilerPreset()] }),
    { name: 'keel-css', closeBundle: () => CSS_FILES.forEach((f) => {
      mkdirSync(dirname(`dist/${f}`), { recursive: true })
      copyFileSync(`src/${f}`, `dist/${f}`)
    }) },
  ],
  build: {
    lib: { entry: 'src/index.ts', formats: ['es'], fileName: 'index' },
    emptyOutDir: false,
    sourcemap: true,
    rolldownOptions: { external },
  },
  test: {
    environment: 'node',
    include: ['tests/**/*.test.ts'],
    setupFiles: ['tests/setup.ts'],
  },
})
