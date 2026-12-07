// Options editors of the builder's Visualization tab (markdown, stat, gauge, time series): typed controls over widget.options;
// unchanged defaults are still written so the stored document is explicit.

import { Checkbox, Group, MultiSelect, NumberInput, SegmentedControl, Select, Stack, Switch, Text, Textarea } from '@mantine/core'
import { t } from '../../i18n/i18n'
import type { DashboardWidget } from '../model/doc'
import { optionsOf, type WidgetOptionsMap } from './widgetOptions'

type EditorProps = { widget: DashboardWidget; onChange: (w: DashboardWidget) => void }

const REDUCE = ['last', 'mean', 'min', 'max', 'sum', 'first', 'count', 'delta', 'range'] as const

const setOption = <K extends keyof WidgetOptionsMap>(type: K, widget: DashboardWidget, patch: Partial<WidgetOptionsMap[K]>): DashboardWidget => ({
  ...widget,
  options: { ...optionsOf(type, widget), ...patch } as unknown as Record<string, unknown>,
})

const label = (key: string) => t(`dashview.opt.${key}`)

function Choice<T extends string>({ name, value, values, onChange }: { name: string; value: T; values: readonly T[]; onChange: (v: T) => void }) {
  return values.length <= 4 ? (
    <Stack gap={2}>
      <Text fz="xs" fw={500}>{label(name)}</Text>
      <SegmentedControl size="xs" fullWidth value={value} onChange={(v) => onChange(v as T)} data-testid={`keel-dash-opt-${name}`}
        data={values.map((v) => ({ value: v, label: t(`dashview.opt.${name}.${v}`) }))} />
    </Stack>
  ) : (
    <Select size="xs" label={label(name)} value={value} allowDeselect={false} onChange={(v) => v && onChange(v as T)} data-testid={`keel-dash-opt-${name}`}
      data={values.map((v) => ({ value: v, label: t(`dashview.opt.${name}.${v}`) }))} />
  )
}

export function MarkdownOptionsEditor({ widget, onChange }: EditorProps) {
  const o = optionsOf('markdown', widget)
  return (
    <Textarea size="xs" label={label('content')} description={t('dashview.opt.contentHint', { example: '${name}' })} autosize minRows={6} maxRows={20} value={o.content}
      styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }} data-testid="keel-dash-opt-content"
      onChange={(e) => onChange(setOption('markdown', widget, { content: e.currentTarget.value }))} />
  )
}

export function StatOptionsEditor({ widget, onChange }: EditorProps) {
  const o = optionsOf('stat', widget)
  const set = (patch: Partial<WidgetOptionsMap['stat']>) => onChange(setOption('stat', widget, patch))
  return (
    <Stack gap="xs">
      <Choice name="reduce" value={o.reduce} values={REDUCE} onChange={(reduce) => set({ reduce })} />
      <Choice name="colorMode" value={o.colorMode} values={['value', 'background', 'none'] as const} onChange={(colorMode) => set({ colorMode })} />
      <Choice name="textMode" value={o.textMode} values={['value', 'valueAndName', 'name'] as const} onChange={(textMode) => set({ textMode })} />
      <Switch size="xs" label={label('sparkline')} checked={o.graph === 'area'} onChange={(e) => set({ graph: e.currentTarget.checked ? 'area' : 'none' })} />
      <Switch size="xs" label={label('showDelta')} checked={o.showDelta} onChange={(e) => set({ showDelta: e.currentTarget.checked })} />
      <Switch size="xs" label={label('deltaInverted')} disabled={!o.showDelta} checked={o.deltaInverted} onChange={(e) => set({ deltaInverted: e.currentTarget.checked })} />
    </Stack>
  )
}

export function GaugeOptionsEditor({ widget, onChange }: EditorProps) {
  const o = optionsOf('gauge', widget)
  const set = (patch: Partial<WidgetOptionsMap['gauge']>) => onChange(setOption('gauge', widget, patch))
  const d = widget.fieldConfig?.defaults ?? {}
  const setRange = (key: 'min' | 'max', v: string | number) =>
    onChange({ ...widget, fieldConfig: { ...widget.fieldConfig, defaults: { ...d, [key]: typeof v === 'number' ? v : undefined } } })
  return (
    <Stack gap="xs">
      <Choice name="reduce" value={o.reduce} values={REDUCE} onChange={(reduce) => set({ reduce })} />
      <Group grow gap="xs">
        <NumberInput size="xs" label={label('min')} value={d.min ?? ''} onChange={(v) => setRange('min', v)} />
        <NumberInput size="xs" label={label('max')} value={d.max ?? ''} onChange={(v) => setRange('max', v)} />
      </Group>
      <Switch size="xs" label={label('showThresholdArcs')} checked={o.showThresholdArcs} onChange={(e) => set({ showThresholdArcs: e.currentTarget.checked })} />
      <Switch size="xs" label={label('showTicks')} checked={o.showTicks} onChange={(e) => set({ showTicks: e.currentTarget.checked })} />
    </Stack>
  )
}

export function TimeseriesOptionsEditor({ widget, onChange }: EditorProps) {
  const o = optionsOf('timeseries', widget)
  const set = (patch: Partial<WidgetOptionsMap['timeseries']>) => onChange(setOption('timeseries', widget, patch))
  const d = widget.fieldConfig?.defaults ?? {}
  return (
    <Stack gap="xs">
      <Choice name="style" value={o.style} values={['line', 'area', 'bars', 'points'] as const} onChange={(style) => set({ style })} />
      <Choice name="interpolation" value={o.interpolation} values={['linear', 'smooth', 'step'] as const} onChange={(interpolation) => set({ interpolation })} />
      <Group grow gap="xs">
        <NumberInput size="xs" label={label('lineWidth')} min={0} max={10} value={o.lineWidth} onChange={(v) => typeof v === 'number' && set({ lineWidth: v })} />
        <NumberInput size="xs" label={label('fillOpacity')} min={0} max={100} step={5} value={o.fillOpacity} onChange={(v) => typeof v === 'number' && set({ fillOpacity: v })} />
      </Group>
      <Choice name="showPoints" value={o.showPoints} values={['auto', 'always', 'never'] as const} onChange={(showPoints) => set({ showPoints })} />
      <Checkbox size="xs" label={label('stacked')} checked={o.stacked} onChange={(e) => set({ stacked: e.currentTarget.checked })} />
      <Choice name="thresholdsStyle" value={d.thresholdsStyle ?? 'off'} values={['off', 'line', 'area'] as const}
        onChange={(thresholdsStyle) => onChange({ ...widget, fieldConfig: { ...widget.fieldConfig, defaults: { ...d, thresholdsStyle } } })} />
      <Choice name="legend" value={o.legend.mode} values={['list', 'table', 'hidden'] as const} onChange={(mode) => set({ legend: { ...o.legend, mode } })} />
      {o.legend.mode !== 'hidden' ? (
        <>
          <Choice name="placement" value={o.legend.placement} values={['bottom', 'right'] as const} onChange={(placement) => set({ legend: { ...o.legend, placement } })} />
          <MultiSelect size="xs" label={label('calcs')} value={o.legend.calcs} data={(['last', 'min', 'max', 'mean'] as const).map((c) => ({ value: c, label: t(`dashview.calc.${c}`) }))}
            onChange={(calcs) => set({ legend: { ...o.legend, calcs: calcs as WidgetOptionsMap['timeseries']['legend']['calcs'] } })} />
        </>
      ) : null}
      <Choice name="tooltip" value={o.tooltip} values={['all', 'single', 'hidden'] as const} onChange={(tooltip) => set({ tooltip })} />
      <Choice name="axis" value={o.axis} values={['auto', 'single'] as const} onChange={(axis) => set({ axis })} />
    </Stack>
  )
}
