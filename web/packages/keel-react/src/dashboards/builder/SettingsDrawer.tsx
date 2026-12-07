import { Divider, Drawer, SegmentedControl, Select, Stack, Switch, TagsInput, Text, Textarea, TextInput } from '@mantine/core'
import { useMeta } from '../../api/hooks'
import { currentLocale, t } from '../../i18n/i18n'
import type { DashboardDoc, DashboardTime } from '../model/doc'
import { LinksEditor } from './LinksEditor'
import { localText, setLocalText } from './model/localText'
import { objectEntities } from './model/queryFactory'
import { EntitySelect } from './pickers'
import { ianaZones, isRangeToken, rangeLabel, rangeOptions, REFRESH_SECONDS, refreshLabel, RELATIVE_TOKENS, PERIOD_TOKENS, ZONE_MODES, zoneLabel } from './timeTokens'

type Change = (doc: DashboardDoc, group?: string) => void

/** Dashboard settings: description, folder, tags, time defaults, refresh, zone, quick ranges, kiosk defaults, context entity, links. */
export function SettingsDrawer({ opened, doc, onChange, onClose }: { opened: boolean; doc: DashboardDoc; onChange: Change; onClose: () => void }) {
  const meta = useMeta().data
  const locale = currentLocale()
  const time = doc.time
  const setTime = (patch: Partial<DashboardTime>, group?: string) => onChange({ ...doc, time: { ...time, ...patch } }, group)
  const zones = [...ZONE_MODES.map((z) => ({ value: z, label: zoneLabel(z) })), ...ianaZones().map((z) => ({ value: z, label: z }))]
  const quickSuggestions = [...RELATIVE_TOKENS, ...PERIOD_TOKENS]
  return (
    <Drawer opened={opened} onClose={onClose} position="right" size="md" title={t('dashbuild.settings')} data-testid="keel-dashbuild-settings-drawer">
      <Stack gap="sm">
        <Textarea size="xs" label={t('dashbuild.settings.description')} autosize minRows={2} value={localText(doc.description, locale)}
          onChange={(e) => onChange({ ...doc, description: setLocalText(doc.description, locale, e.currentTarget.value) || undefined }, 'description')} />
        <TextInput size="xs" label={t('dashbuild.settings.folder')} placeholder={t('dashbuild.settings.folderHint')} value={doc.folder ?? ''}
          onChange={(e) => onChange({ ...doc, folder: e.currentTarget.value || undefined }, 'folder')} data-testid="keel-dashbuild-folder" />
        <TagsInput size="xs" label={t('dashbuild.settings.tags')} value={doc.tags ?? []} onChange={(tags) => onChange({ ...doc, tags: tags.length ? tags : undefined })} clearable />

        <Divider label={t('dashbuild.settings.time')} labelPosition="left" />
        <Select size="xs" label={t('dashbuild.settings.from')} data={rangeOptions()} value={time.from} searchable
          onChange={(v) => v && setTime({ from: v, to: PERIOD_TOKENS.includes(v) ? undefined : (time.to ?? 'now') })} data-testid="keel-dashbuild-time-from" />
        {!PERIOD_TOKENS.includes(time.from) ? (
          <TextInput size="xs" label={t('dashbuild.settings.to')} value={time.to ?? 'now'} description={rangeLabel(time.to ?? 'now')}
            error={time.to && !isRangeToken(time.to) ? t('dashbuild.settings.invalidToken') : undefined}
            onChange={(e) => setTime({ to: e.currentTarget.value || undefined }, 'time.to')} />
        ) : null}
        <Select size="xs" label={t('dashbuild.settings.zone')} data={zones} value={time.zone ?? 'business'} searchable
          description={t('dashbuild.settings.zoneHint')} onChange={(v) => setTime({ zone: v && v !== 'business' ? v : undefined })} />
        <Select size="xs" label={t('dashbuild.settings.refresh')} value={String(time.refresh ?? 0)}
          data={REFRESH_SECONDS.map((s) => ({ value: String(s), label: refreshLabel(s) }))} onChange={(v) => setTime({ refresh: Number(v) || undefined })} />
        <TagsInput size="xs" label={t('dashbuild.settings.quickRanges')} description={t('dashbuild.settings.quickRangesHint')} data={quickSuggestions}
          value={time.quickRanges ?? []} onChange={(v) => setTime({ quickRanges: v.filter(isRangeToken).length ? v.filter(isRangeToken) : undefined })} clearable />
        <Switch size="xs" label={t('dashbuild.settings.timeEditable')} checked={time.editable !== false}
          onChange={(e) => setTime({ editable: e.currentTarget.checked ? undefined : false })} />

        <Divider label={t('dashbuild.settings.kiosk')} labelPosition="left" />
        <Stack gap={4}>
          <Text fz="xs" fw={500}>{t('dashbuild.settings.density')}</Text>
          <SegmentedControl size="xs" value={doc.kiosk?.density ?? 'normal'}
            data={[{ value: 'normal', label: t('dashbuild.settings.densityNormal') }, { value: 'tv', label: t('dashbuild.settings.densityTv') }]}
            onChange={(v) => onChange({ ...doc, kiosk: { ...doc.kiosk, density: v as 'normal' | 'tv' } })} />
          <Text fz="xs" fw={500}>{t('dashbuild.settings.theme')}</Text>
          <SegmentedControl size="xs" value={doc.kiosk?.theme ?? 'auto'}
            data={(['auto', 'dark', 'light'] as const).map((v) => ({ value: v, label: t(`dashbuild.settings.theme.${v}`) }))}
            onChange={(v) => onChange({ ...doc, kiosk: { ...doc.kiosk, theme: v as 'auto' | 'dark' | 'light' } })} />
        </Stack>

        <Divider label={t('dashbuild.settings.context')} labelPosition="left" />
        <EntitySelect entities={objectEntities(meta)} value={doc.context?.entity} clearable label={t('dashbuild.settings.contextEntity')}
          onChange={(entity) => onChange({ ...doc, context: entity ? { entity } : undefined })} testId="keel-dashbuild-context" />
        <Text fz="xs" c="dimmed">{t('dashbuild.settings.contextHint')}</Text>

        <Divider label={t('dashbuild.settings.links')} labelPosition="left" />
        <LinksEditor links={doc.links ?? []} onChange={(links) => onChange({ ...doc, links: links.length ? links : undefined }, 'links')} />
      </Stack>
    </Drawer>
  )
}
