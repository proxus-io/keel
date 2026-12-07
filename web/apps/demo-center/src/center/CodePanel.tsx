import { CodeHighlightTabs, type CodeHighlightTabsCode } from '@mantine/code-highlight'
import { Alert, Group, Loader, Switch, Text } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { CodeRef } from '../catalog/types'
import { extract } from '../code/regions'
import { hasSource, languageOf, loadSource } from '../code/sources'
import { useCenterI18n } from './i18n'

const fileName = (ref: CodeRef) => ref.title ?? `${ref.path.split('/').pop()}${ref.region ? ` · ${ref.region}` : ''}`

const loadAll = async (refs: CodeRef[], full: boolean): Promise<CodeHighlightTabsCode[]> =>
  Promise.all(
    refs.map(async (ref) => {
      if (!hasSource(ref.path)) return { fileName: fileName(ref), language: 'text', code: `// ${ref.path} is not bundled with the demo center.` }
      const text = await loadSource(ref.path)
      const code = extract(text, full ? undefined : ref.region) ?? `// region "${ref.region}" not found in ${ref.path}`
      return { fileName: fileName(ref), language: languageOf(ref.path), code }
    }),
  )

/** The feature's code: one tab per entry, trimmed to its demo region (or the full file), highlighted with Shiki. */
export function CodePanel({ refs, testId = 'code-panel' }: { refs: CodeRef[]; testId?: string }) {
  const { t } = useCenterI18n()
  const [full, setFull] = useState(false)
  const [active, setActive] = useState(0)
  const query = useQuery({ queryKey: ['code', refs.map((r) => `${r.path}#${r.region ?? ''}`).join('|'), full], queryFn: () => loadAll(refs, full), staleTime: Infinity })
  return (
    <div data-testid={testId}>
      <Group justify="space-between" mb={6}>
        <Text fz="xs" c="dimmed" truncate data-testid="code-path">
          {refs[active]?.path}
        </Text>
        <Switch size="xs" label={t('fullFile')} checked={full} onChange={(e) => setFull(e.currentTarget.checked)} />
      </Group>
      {query.isLoading ? <Loader size="sm" /> : null}
      {query.error ? <Alert color="red">{String(query.error)}</Alert> : null}
      {query.data ? (
        <CodeHighlightTabs
          code={query.data}
          activeTab={Math.min(active, query.data.length - 1)}
          onTabChange={setActive}
          withExpandButton
          defaultExpanded
          maxCollapsedHeight={320}
          withBorder
          radius="sm"
        />
      ) : null}
    </div>
  )
}
