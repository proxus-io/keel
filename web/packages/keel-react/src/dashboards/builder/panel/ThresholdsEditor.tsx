import { ActionIcon, Button, Group, NumberInput, SegmentedControl, Select, Stack, Text, TextInput } from '@mantine/core'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { currentLocale, t } from '../../../i18n/i18n'
import type { FieldDefaults, ValueMapping } from '../../model/doc'
import { localText, setLocalText } from '../model/localText'
import { sortThresholds } from '../model/queryModel'
import { ColorField } from './ColorField'

type Steps = NonNullable<FieldDefaults['thresholds']>
type Style = FieldDefaults['thresholdsStyle']

const NEXT_COLORS = ['yellow', 'orange', 'red', 'grape']

/** Ascending threshold steps (the base step has no value) with a color each, and how charts draw them. */
export function ThresholdsEditor({ value, style, onChange }: { value: Steps | undefined; style: Style; onChange: (steps: Steps | undefined, style: Style) => void }) {
  const steps = value ?? []
  const set = (next: Steps) => onChange(next.length ? next : undefined, style)
  const add = () => {
    const base = steps.length ? steps : [{ value: null, color: 'green' }]
    const last = base.reduce((m, s) => (s.value !== null && s.value > m ? s.value : m), 0)
    set(sortThresholds([...base, { value: last + 10, color: NEXT_COLORS[(base.length - 1) % NEXT_COLORS.length]! }]))
  }
  return (
    <Stack gap={4} data-testid="keel-dashbuild-thresholds">
      <Group justify="space-between">
        <Text fz="xs" fw={500}>{t('dashbuild.field.thresholds')}</Text>
        {steps.length ? (
          <SegmentedControl size="xs" value={style ?? 'off'} onChange={(s) => onChange(value, s === 'off' ? undefined : (s as Style))}
            data={(['off', 'line', 'area'] as const).map((s) => ({ value: s, label: t(`dashbuild.field.thresholdsStyle.${s}`) }))} />
        ) : null}
      </Group>
      {[...steps].reverse().map((s) => {
        const index = steps.indexOf(s)
        return (
          <Group key={index} gap={6} wrap="nowrap">
            <ColorField value={s.color} onChange={(color) => set(steps.map((x, j) => (j === index ? { ...x, color } : x)))} />
            {s.value === null ? (
              <Text fz="xs" c="dimmed" style={{ flex: 1 }}>{t('dashbuild.field.base')}</Text>
            ) : (
              <NumberInput size="xs" style={{ flex: 1 }} value={s.value} aria-label={t('dashbuild.field.thresholdValue')}
                onChange={(v) => typeof v === 'number' && set(steps.map((x, j) => (j === index ? { ...x, value: v } : x)))}
                onBlur={() => set(sortThresholds(steps))} />
            )}
            <ActionIcon variant="subtle" color="red" disabled={s.value === null} onClick={() => set(steps.filter((_, j) => j !== index))} aria-label={t('dashbuild.remove')}>
              <IconTrash size={14} />
            </ActionIcon>
          </Group>
        )
      })}
      <Button size="compact-xs" variant="subtle" leftSection={<IconPlus size={12} />} onClick={add} style={{ alignSelf: 'flex-start' }} data-testid="keel-dashbuild-threshold-add">
        {t('dashbuild.field.addThreshold')}
      </Button>
    </Stack>
  )
}

/** Value → text / color mappings (exact values or numeric ranges): state lamps, state timelines, tables. */
export function MappingsEditor({ value, onChange }: { value: ValueMapping[]; onChange: (next: ValueMapping[]) => void }) {
  const locale = currentLocale()
  const set = (i: number, m: ValueMapping) => onChange(value.map((x, j) => (j === i ? m : x)))
  const num = (v: string | number) => (typeof v === 'number' ? v : undefined)
  return (
    <Stack gap={4} data-testid="keel-dashbuild-mappings">
      <Text fz="xs" fw={500}>{t('dashbuild.field.mappings')}</Text>
      {value.map((m, i) => (
        <Group key={i} gap={4} wrap="nowrap" align="flex-end">
          <Select size="xs" w={90} value={m.type} allowDeselect={false} aria-label={t('dashbuild.field.mappingType')}
            data={[{ value: 'value', label: t('dashbuild.field.mapping.value') }, { value: 'range', label: t('dashbuild.field.mapping.range') }]}
            onChange={(type) => set(i, type === 'range' ? { type: 'range', text: m.text, color: m.color } : { type: 'value', value: '', text: m.text, color: m.color })} />
          {m.type === 'value' ? (
            <TextInput size="xs" style={{ flex: 1 }} placeholder={t('dashbuild.field.mapping.value')} value={m.value} onChange={(e) => set(i, { ...m, value: e.currentTarget.value })} />
          ) : (
            <>
              <NumberInput size="xs" style={{ flex: 1 }} placeholder={t('dashbuild.field.mapping.from')} value={m.from ?? ''} onChange={(v) => set(i, { ...m, from: num(v) })} />
              <NumberInput size="xs" style={{ flex: 1 }} placeholder={t('dashbuild.field.mapping.to')} value={m.to ?? ''} onChange={(v) => set(i, { ...m, to: num(v) })} />
            </>
          )}
          <TextInput size="xs" style={{ flex: 1 }} placeholder={t('dashbuild.field.mapping.text')} value={localText(m.text, locale)}
            onChange={(e) => set(i, { ...m, text: setLocalText(m.text, locale, e.currentTarget.value) || undefined })} />
          <ColorField value={m.color} onChange={(color) => set(i, { ...m, color })} />
          <ActionIcon variant="subtle" color="red" onClick={() => onChange(value.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}>
            <IconTrash size={14} />
          </ActionIcon>
        </Group>
      ))}
      <Button size="compact-xs" variant="subtle" leftSection={<IconPlus size={12} />} style={{ alignSelf: 'flex-start' }}
        onClick={() => onChange([...value, { type: 'value', value: '', color: 'green' }])} data-testid="keel-dashbuild-mapping-add">
        {t('dashbuild.field.addMapping')}
      </Button>
    </Stack>
  )
}
