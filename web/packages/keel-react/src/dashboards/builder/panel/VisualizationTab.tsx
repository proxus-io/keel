import { Alert, Button, Group, NumberInput, SimpleGrid, Stack, Switch, Text, Textarea, TextInput, Tooltip, UnstyledButton } from '@mantine/core'
import { useState } from 'react'
import { useMeta } from '../../../api/hooks'
import { currentLocale, t } from '../../../i18n/i18n'
import type { DashboardWidget } from '../../model/doc'
import { listWidgets } from '../../registry'
import { compatibleKinds, widgetCatalog } from '../model/catalog'
import { localText, setLocalText } from '../model/localText'
import { switchType } from '../model/switchType'
import { WidgetIcon } from '../widgetIcons'

type Change = (w: DashboardWidget, group?: string) => void

/** Kind switcher (keeps what fits), description, cross-filter, and the kind's options (its own editor, else a generic form). */
export function VisualizationTab({ widget, onChange }: { widget: DashboardWidget; onChange: Change }) {
  const meta = useMeta().data
  const locale = currentLocale()
  const catalog = widgetCatalog(listWidgets())
  const compatible = new Set(compatibleKinds(catalog, widget).map((e) => e.type))
  const entry = catalog.find((e) => e.type === widget.type)
  const OptionsEditor = entry?.definition?.OptionsEditor
  return (
    <Stack gap="sm">
      <Text fz="xs" fw={500}>{t('dashbuild.viz.type')}</Text>
      <SimpleGrid cols={5} spacing={4}>
        {catalog.map((e) => (
          <Tooltip key={e.type} label={compatible.has(e.type) || e.type === widget.type ? t(e.label) : `${t(e.label)} – ${t('dashbuild.viz.newQuery')}`}>
            <UnstyledButton onClick={() => e.type !== widget.type && onChange(switchType(widget, e, meta))} aria-pressed={e.type === widget.type}
              aria-label={t(e.label)} data-testid="keel-dashbuild-viz-type" data-type={e.type}
              style={{
                display: 'flex', justifyContent: 'center', padding: 6, borderRadius: 'var(--mantine-radius-sm)',
                border: `1px solid ${e.type === widget.type ? 'var(--mantine-primary-color-filled)' : 'var(--mantine-color-default-border)'}`,
                opacity: compatible.has(e.type) || e.type === widget.type ? 1 : 0.55,
              }}>
              <WidgetIcon entry={e} size={20} />
            </UnstyledButton>
          </Tooltip>
        ))}
      </SimpleGrid>
      <Textarea size="xs" label={t('dashbuild.viz.description')} autosize minRows={1} value={localText(widget.description, locale)}
        onChange={(e) => onChange({ ...widget, description: setLocalText(widget.description, locale, e.currentTarget.value) || undefined }, 'description')} />
      {widget.queries?.some((q) => q.source === 'entity') ? (
        <Switch size="xs" label={t('dashbuild.viz.crossFilter')} description={t('dashbuild.viz.crossFilterHint')}
          checked={widget.crossFilter ?? (widget.type === 'bar' || widget.type === 'pie' || widget.type === 'table')}
          onChange={(e) => onChange({ ...widget, crossFilter: e.currentTarget.checked })} />
      ) : null}
      <Text fz="xs" fw={500}>{t('dashbuild.viz.options')}</Text>
      {OptionsEditor ? <OptionsEditor widget={widget} onChange={(w) => onChange(w, 'options')} /> : (
        <GenericOptions options={{ ...(entry?.create().options ?? {}), ...(widget.options ?? {}) }}
          onChange={(options, group) => onChange({ ...widget, options: Object.keys(options).length ? options : undefined }, group)} />
      )}
    </Stack>
  )
}

/** Form over the option values (booleans, numbers, texts); everything else as JSON. */
function GenericOptions({ options, onChange }: { options: Record<string, unknown>; onChange: (o: Record<string, unknown>, group?: string) => void }) {
  const [json, setJson] = useState<string | null>(null)
  const entries = Object.entries(options)
  const simple = entries.filter(([, v]) => typeof v === 'boolean' || typeof v === 'number' || typeof v === 'string')
  const complex = entries.length - simple.length
  const set = (key: string, value: unknown) => onChange({ ...options, [key]: value }, `option.${key}`)
  let jsonError = false
  if (json !== null) {
    try {
      const parsed: unknown = JSON.parse(json)
      jsonError = typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)
    } catch {
      jsonError = true
    }
  }
  if (json !== null) {
    return (
      <Stack gap="xs">
        <Textarea size="xs" autosize minRows={4} maxRows={16} value={json} onChange={(e) => setJson(e.currentTarget.value)} spellCheck={false}
          styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }} error={jsonError ? t('dashbuild.viz.jsonInvalid') : undefined} />
        <Group gap="xs">
          <Button size="compact-xs" disabled={jsonError} onClick={() => { onChange(JSON.parse(json) as Record<string, unknown>); setJson(null) }}>{t('dashbuild.apply')}</Button>
          <Button size="compact-xs" variant="default" onClick={() => setJson(null)}>{t('common.cancel')}</Button>
        </Group>
      </Stack>
    )
  }
  return (
    <Stack gap="xs" data-testid="keel-dashbuild-options">
      {entries.length === 0 ? <Text fz="xs" c="dimmed">{t('dashbuild.viz.noOptions')}</Text> : null}
      {simple.map(([key, value]) =>
        typeof value === 'boolean' ? (
          <Switch key={key} size="xs" label={key} checked={value} onChange={(e) => set(key, e.currentTarget.checked)} />
        ) : typeof value === 'number' ? (
          <NumberInput key={key} size="xs" label={key} value={value} onChange={(v) => set(key, typeof v === 'number' ? v : 0)} />
        ) : key === 'content' || key === 'markdown' || (value as string).length > 60 ? (
          <Textarea key={key} size="xs" label={key} autosize minRows={3} value={value as string} onChange={(e) => set(key, e.currentTarget.value)} />
        ) : (
          <TextInput key={key} size="xs" label={key} value={value as string} onChange={(e) => set(key, e.currentTarget.value)} />
        ),
      )}
      {complex > 0 ? <Alert color="gray" variant="light" p="xs"><Text fz="xs">{t('dashbuild.viz.complexOptions', { count: complex })}</Text></Alert> : null}
      <Button size="compact-xs" variant="subtle" style={{ alignSelf: 'flex-start' }} onClick={() => setJson(JSON.stringify(options, null, 2))}>
        {t('dashbuild.viz.editJson')}
      </Button>
    </Stack>
  )
}
