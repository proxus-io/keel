import { Button, Checkbox, Group, Stack } from '@mantine/core'
import { useState } from 'react'
import { useCenterI18n } from './i18n'
import { Markdown } from './Markdown'

const storageKey = (featureId: string) => `keel.demo.try.${featureId}`

/** Numbered try-this steps with progress kept in localStorage. */
export function TryThis({ featureId, steps }: { featureId: string; steps: string[] }) {
  const { t } = useCenterI18n()
  const [done, setDone] = useState<number[]>(() => {
    try {
      return JSON.parse(localStorage.getItem(storageKey(featureId)) ?? '[]') as number[]
    } catch {
      return []
    }
  })
  const save = (next: number[]) => {
    setDone(next)
    localStorage.setItem(storageKey(featureId), JSON.stringify(next))
  }
  return (
    <Stack gap={6} data-testid="try-this">
      {steps.map((step, i) => (
        <Checkbox
          key={i}
          checked={done.includes(i)}
          onChange={(e) => save(e.currentTarget.checked ? [...done, i] : done.filter((d) => d !== i))}
          label={
            <span>
              {i + 1}. <Markdown text={step} />
            </span>
          }
        />
      ))}
      {done.length > 0 ? (
        <Group>
          <Button variant="subtle" size="compact-xs" onClick={() => save([])}>
            {t('reset')}
          </Button>
        </Group>
      ) : null}
    </Stack>
  )
}
