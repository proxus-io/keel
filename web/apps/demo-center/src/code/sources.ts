// Raw demo sources, loaded lazily from the repository (one chunk per file): the code shown is the code that runs.
type Loader = () => Promise<string>

const cs = import.meta.glob<string>(
  ['../../../../../samples/DemoCenter.{Module,Host}/**/*.cs', '!**/bin/**', '!**/obj/**'],
  { query: '?raw', import: 'default' },
)
const json = import.meta.glob<string>(
  ['../../../../../samples/DemoCenter.Module/**/*.json', '!**/bin/**', '!**/obj/**', '!**/feature.json'],
  { query: '?raw', import: 'default' },
)
const web = import.meta.glob<string>(['../**/*.{ts,tsx}', '!../generated/**', '!../code/**', '!../gallery/**'], { query: '?raw', import: 'default' })
const tests = import.meta.glob<string>('../../tests/e2e/**/*.spec.ts', { query: '?raw', import: 'default' })
// Framework sources a feature shows by name; kept narrow so the viewer does not bundle all of keel-react.
const framework = import.meta.glob<string>('../../../../packages/keel-react/src/dashboards/expr/*.ts', { query: '?raw', import: 'default' })

/** This file's directory, repo-relative (the glob keys are relative to it). */
const BASE = 'web/apps/demo-center/src/code'

/** Resolves a glob key against BASE into a repo-relative path. */
export const normalize = (key: string, base = BASE): string => {
  const parts = base.split('/')
  for (const segment of key.split('/')) {
    if (segment === '..') parts.pop()
    else if (segment !== '.' && segment !== '') parts.push(segment)
  }
  return parts.join('/')
}

const index = new Map<string, Loader>()
for (const map of [cs, json, web, tests, framework]) for (const [key, load] of Object.entries(map)) index.set(normalize(key), load)

/** Repo-relative paths the viewer can show. */
export const sourcePaths = (): string[] => [...index.keys()].sort()

export const hasSource = (repoPath: string): boolean => index.has(repoPath)

export const loadSource = async (repoPath: string): Promise<string> => {
  const load = index.get(repoPath)
  if (!load) throw new Error(`Source not bundled: ${repoPath}`)
  return load()
}

/** Shiki language id for a path. */
export const languageOf = (path: string): string =>
  path.endsWith('.cs') ? 'csharp' : path.endsWith('.tsx') ? 'tsx' : path.endsWith('.ts') ? 'typescript' : path.endsWith('.json') ? 'json' : path.endsWith('.sql') ? 'sql' : 'text'
