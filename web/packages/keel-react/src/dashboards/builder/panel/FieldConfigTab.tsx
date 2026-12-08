import { Autocomplete, Group, NumberInput, SegmentedControl, Select, Stack, Text, TextInput } from '@mantine/core'
import { currentLocale, t } from '../../../i18n/i18n'
import type { FieldDefaults } from '../../model/doc'
import { localText, setLocalText } from '../model/localText'
import { UNIT_GROUPS } from '../model/queryModel'
import { ColorField } from './ColorField'
import { MappingsEditor, ThresholdsEditor } from './ThresholdsEditor'

/** Unit choices grouped by quantity (free text allowed by the inputs using them). */
export const unitData = () => UNIT_GROUPS.map((g) => ({ group: t(`dashbuild.unitGroup.${g.group}`), items: g.units }))

/** Display settings of values: name, unit, decimals, range, thresholds, value mappings, color mode, no-value text. */
export function FieldDefaultsForm({ value, onChange, compact }: { value: FieldDefaults; onChange: (next: FieldDefaults, group?: string) => void; compact?: boolean }) {
  const locale = currentLocale()
  const set = (patch: Partial<FieldDefaults>, group?: string) => {
    const next: FieldDefaults = { ...value, ...patch }
    for (const k of Object.keys(next) as (keyof FieldDefaults)[]) if (next[k] === undefined) delete next[k]
    onChange(next, group)
  }
  const num = (v: string | number) => (typeof v === 'number' ? v : undefined)
  const mode = value.color?.mode ?? 'palette'
  return (
    <Stack gap="xs">
      <Group grow gap="xs">
        <TextInput size="xs" label={t('dashbuild.field.displayName')} value={localText(value.displayName, locale)}
          onChange={(e) => set({ displayName: setLocalText(value.displayName, locale, e.currentTarget.value) || undefined }, 'field.name')} />
        <Autocomplete size="xs" label={t('dashbuild.field.unit')} data={unitData()} value={value.unit ?? ''} description={compact ? undefined : t('dashbuild.field.unitHint')}
          onChange={(unit) => set({ unit: unit || undefined }, 'field.unit')} data-testid="keel-dashbuild-unit" />
      </Group>
      <Group grow gap="xs">
        <NumberInput size="xs" label={t('dashbuild.field.decimals')} min={0} max={10} value={value.decimals ?? ''} onChange={(v) => set({ decimals: num(v) })} />
        <NumberInput size="xs" label={t('dashbuild.field.min')} value={value.min ?? ''} onChange={(v) => set({ min: num(v) })} />
        <NumberInput size="xs" label={t('dashbuild.field.max')} value={value.max ?? ''} onChange={(v) => set({ max: num(v) })} />
      </Group>
      <Group grow gap="xs">
        <Select size="xs" label={t('dashbuild.field.axisPlacement')} value={value.axisPlacement ?? 'auto'} allowDeselect={false}
          data={(['auto', 'left', 'right', 'hidden'] as const).map((p) => ({ value: p, label: t(`dashbuild.field.axisPlacement.${p}`) }))}
          onChange={(p) => set({ axisPlacement: p === 'left' || p === 'right' || p === 'hidden' ? p : undefined })} data-testid="keel-dashbuild-axis-placement" />
        <NumberInput size="xs" label={t('dashbuild.field.axisSoftMin')} value={value.axisSoftMin ?? ''} onChange={(v) => set({ axisSoftMin: num(v) })} />
        <NumberInput size="xs" label={t('dashbuild.field.axisSoftMax')} value={value.axisSoftMax ?? ''} onChange={(v) => set({ axisSoftMax: num(v) })} />
      </Group>
      <Stack gap={4}>
        <Text fz="xs" fw={500}>{t('dashbuild.field.colorMode')}</Text>
        <Group gap="xs">
          <SegmentedControl size="xs" value={mode}
            data={(['palette', 'thresholds', 'fixed'] as const).map((m) => ({ value: m, label: t(`dashbuild.field.colorMode.${m}`) }))}
            onChange={(m) => set({ color: m === 'palette' ? undefined : { mode: m as 'fixed' | 'thresholds', ...(m === 'fixed' ? { fixed: value.color?.fixed ?? 'blue' } : {}) } })} />
          {mode === 'fixed' ? <ColorField value={value.color?.fixed} onChange={(fixed) => set({ color: { mode: 'fixed', fixed } })} /> : null}
        </Group>
      </Stack>
      <ThresholdsEditor value={value.thresholds} style={value.thresholdsStyle}
        onChange={(thresholds, thresholdsStyle) => set({ thresholds, thresholdsStyle }, 'field.thresholds')} />
      <MappingsEditor value={value.mappings ?? []} onChange={(mappings) => set({ mappings: mappings.length ? mappings : undefined }, 'field.mappings')} />
      <TextInput size="xs" label={t('dashbuild.field.noValue')} placeholder="–" value={value.noValue ?? ''} onChange={(e) => set({ noValue: e.currentTarget.value || undefined }, 'field.noValue')} />
    </Stack>
  )
}
