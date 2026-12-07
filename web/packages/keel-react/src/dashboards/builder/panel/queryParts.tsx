// Small editors shared by the query forms: series lists, object references (variable or fixed objects), live streaming, bucket.

import { ActionIcon, Button, Group, NumberInput, SegmentedControl, Select, Stack, Switch, Text } from '@mantine/core'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { t } from '../../../i18n/i18n'
import { ObjectPicker } from '../pickers'

export type SeriesFn = 'avg' | 'min' | 'max' | 'sum' | 'count' | 'last'
export const SERIES_FNS: SeriesFn[] = ['avg', 'min', 'max', 'sum', 'count', 'last']
export const AGG_FNS = ['count', 'sum', 'avg', 'min', 'max'] as const
export const BUCKETS = ['auto', '1m', '5m', '15m', '1h', '6h', '1d', 'shift', 'productionDay']

const fnItems = (fns: readonly string[]) => fns.map((f) => ({ value: f, label: t(`dashbuild.fn.${f}`) }))

/** Fields with an aggregate (telemetry series, object series). */
export function SeriesList({ value, onChange, fields }: {
  value: readonly { field: string; fn: SeriesFn }[]
  onChange: (next: { field: string; fn: SeriesFn }[]) => void
  fields: { value: string; label: string }[]
}) {
  const set = (i: number, patch: Partial<{ field: string; fn: SeriesFn }>) => onChange(value.map((s, j) => (j === i ? { ...s, ...patch } : s)))
  return (
    <Stack gap={4}>
      <Text fz="xs" fw={500}>{t('dashbuild.query.series')}</Text>
      {value.map((s, i) => (
        <Group key={i} gap={4} wrap="nowrap">
          <Select size="xs" style={{ flex: 1 }} data={fields} value={s.field || null} searchable onChange={(f) => f && set(i, { field: f })} aria-label={t('dashbuild.query.field')} />
          <Select size="xs" w={110} data={fnItems(SERIES_FNS)} value={s.fn} onChange={(fn) => fn && set(i, { fn: fn as SeriesFn })} aria-label={t('dashbuild.query.fn')} />
          <ActionIcon variant="subtle" color="red" disabled={value.length < 2} onClick={() => onChange(value.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}>
            <IconTrash size={14} />
          </ActionIcon>
        </Group>
      ))}
      <Button size="compact-xs" variant="subtle" leftSection={<IconPlus size={12} />} style={{ alignSelf: 'flex-start' }} disabled={fields.length === 0}
        onClick={() => onChange([...value, { field: fields[0]?.value ?? '', fn: 'avg' }])}>
        {t('dashbuild.query.addSeries')}
      </Button>
    </Stack>
  )
}

/** Aggregates of an entity query (count needs no field). */
export function AggregatesList({ value, onChange, fields }: {
  value: readonly { field?: string; fn: (typeof AGG_FNS)[number] }[]
  onChange: (next: { field?: string; fn: (typeof AGG_FNS)[number] }[]) => void
  fields: { value: string; label: string }[]
}) {
  const set = (i: number, patch: Partial<{ field?: string; fn: (typeof AGG_FNS)[number] }>) =>
    onChange(value.map((a, j) => (j === i ? { ...a, ...patch } : a)))
  return (
    <Stack gap={4}>
      <Text fz="xs" fw={500}>{t('dashbuild.query.aggregates')}</Text>
      {value.map((a, i) => (
        <Group key={i} gap={4} wrap="nowrap">
          <Select size="xs" w={110} data={fnItems(AGG_FNS)} value={a.fn} aria-label={t('dashbuild.query.fn')}
            onChange={(fn) => fn && set(i, fn === 'count' ? { fn, field: undefined } : { fn: fn as (typeof AGG_FNS)[number], field: a.field ?? fields[0]?.value })} />
          {a.fn !== 'count' ? (
            <Select size="xs" style={{ flex: 1 }} data={fields} value={a.field ?? null} searchable onChange={(f) => set(i, { field: f ?? undefined })} aria-label={t('dashbuild.query.field')} />
          ) : <Text fz="xs" c="dimmed" style={{ flex: 1 }}>{t('dashbuild.query.rows')}</Text>}
          <ActionIcon variant="subtle" color="red" onClick={() => onChange(value.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}>
            <IconTrash size={14} />
          </ActionIcon>
        </Group>
      ))}
      <Button size="compact-xs" variant="subtle" leftSection={<IconPlus size={12} />} style={{ alignSelf: 'flex-start' }}
        onClick={() => onChange([...value, { fn: 'count' }])}>
        {t('dashbuild.query.addAggregate')}
      </Button>
    </Stack>
  )
}

/** One object or several: a dashboard variable ($machine, $this) or fixed objects. */
export function ObjectRef({ entityId, value, onChange, variables, multiple, label }: {
  entityId: string
  value: string | string[] | { param: string }
  onChange: (next: string | string[] | { param: string }) => void
  variables: readonly string[]
  multiple?: boolean
  label: string
}) {
  const byVariable = typeof value === 'object' && !Array.isArray(value)
  const ids = byVariable ? [] : Array.isArray(value) ? value : value ? [value] : []
  const fixed = (next: string[]) => onChange(multiple ? next : (next[0] ?? ''))
  return (
    <Stack gap={4}>
      <Group justify="space-between">
        <Text fz="xs" fw={500}>{label}</Text>
        <SegmentedControl size="xs" value={byVariable ? 'variable' : 'fixed'}
          data={[{ value: 'variable', label: t('dashbuild.query.byVariable') }, { value: 'fixed', label: t('dashbuild.query.fixedObjects') }]}
          onChange={(m) => (m === 'variable' ? onChange({ param: variables[0] ?? 'this' }) : fixed([]))} />
      </Group>
      {byVariable ? (
        <Select size="xs" data={variables.map((v) => ({ value: v, label: `$${v}` }))} value={value.param} onChange={(p) => p && onChange({ param: p })}
          aria-label={t('dashbuild.filter.variable')} error={variables.length === 0 ? t('dashbuild.query.noObjectVariable') : undefined} />
      ) : (
        <ObjectPicker entityId={entityId} multiple={multiple} label="" value={ids} onChange={fixed} />
      )}
    </Stack>
  )
}

/** Live streaming of new values (telemetry / series): mode and maximum rate. */
export function LiveField({ value, onChange, windowMode = true }: {
  value: { mode: 'last' | 'window'; maxHz?: number } | undefined
  onChange: (next: { mode: 'last' | 'window'; maxHz?: number } | undefined) => void
  windowMode?: boolean
}) {
  return (
    <Stack gap={4}>
      <Switch size="xs" label={t('dashbuild.query.live')} description={t('dashbuild.query.liveHint')} checked={!!value}
        onChange={(e) => onChange(e.currentTarget.checked ? { mode: windowMode ? 'window' : 'last', maxHz: 1 } : undefined)} data-testid="keel-dashbuild-live" />
      {value ? (
        <Group gap="xs" grow>
          {windowMode ? (
            <Select size="xs" label={t('dashbuild.query.liveMode')} value={value.mode} onChange={(m) => m && onChange({ ...value, mode: m as 'last' | 'window' })}
              data={[{ value: 'window', label: t('dashbuild.query.liveWindow') }, { value: 'last', label: t('dashbuild.query.liveLast') }]} />
          ) : null}
          <NumberInput size="xs" label={t('dashbuild.query.maxHz')} min={0.1} max={10} step={0.5} decimalScale={1} value={value.maxHz ?? 1}
            onChange={(v) => onChange({ ...value, maxHz: typeof v === 'number' ? v : undefined })} />
        </Group>
      ) : null}
    </Stack>
  )
}

export function BucketSelect({ value, onChange }: { value: string | undefined; onChange: (next: string | undefined) => void }) {
  return (
    <Select size="xs" label={t('dashbuild.query.bucket')} value={value ?? 'auto'} onChange={(b) => onChange(b && b !== 'auto' ? b : 'auto')}
      data={BUCKETS.map((b) => ({ value: b, label: t(`dashbuild.bucket.${b}`) }))} />
  )
}
