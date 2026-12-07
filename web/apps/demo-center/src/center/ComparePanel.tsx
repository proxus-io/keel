import { Select, SimpleGrid, Stack } from '@mantine/core'
import { useState } from 'react'
import type { DemoSpec } from '../catalog/types'
import { DemoFrame } from './DemoFrame'
import { personaLabel, usePersonas } from './PersonaBar'

/** Two frames side by side with independent personas (roles, tenants, or the same persona twice for concurrency). */
export function ComparePanel({ demo, initial, personas, locale }: { demo: DemoSpec; initial: [string, string]; personas: string[]; locale: string }) {
  const info = usePersonas()
  const [left, setLeft] = useState(initial[0])
  const [right, setRight] = useState(initial[1])
  const options = personas.map((p) => ({ value: p, label: personaLabel(p, info.data) }))
  return (
    <SimpleGrid cols={{ base: 1, lg: 2 }} data-testid="compare-panel">
      {[
        [left, setLeft, 'compare-left'] as const,
        [right, setRight, 'compare-right'] as const,
      ].map(([persona, set, id]) => (
        <Stack key={id} gap={6}>
          <Select size="xs" data={options} value={persona} onChange={(v) => v && set(v)} allowDeselect={false} aria-label={id} />
          <DemoFrame demo={demo} persona={persona} height={demo.height ?? 520} testId={id} reloadKey={locale} />
        </Stack>
      ))}
    </SimpleGrid>
  )
}
