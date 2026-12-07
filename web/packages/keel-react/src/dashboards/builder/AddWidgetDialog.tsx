import { Badge, Group, Modal, NavLink, ScrollArea, SimpleGrid, Stack, Text, TextInput, UnstyledButton } from '@mantine/core'
import { IconSearch } from '@tabler/icons-react'
import { useState } from 'react'
import { useMeta } from '../../api/hooks'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { listWidgets } from '../registry'
import { suggestWidgets, widgetCatalog, type CatalogEntry, type PickerSource } from './model/catalog'
import { entitiesFor, hasAlarms } from './model/queryFactory'
import { SourceIcon, WidgetIcon } from './widgetIcons'

const SOURCES: PickerSource[] = ['telemetry', 'objectSeries', 'entity', 'alarms', 'static']

export interface WidgetPick {
  entry: CatalogEntry
  source: PickerSource
  entity?: EntityMeta
}

/**
 * Data-first "Add widget": choose what to show (a telemetry signal, machine series, business data, alarms or plain content), then the
 * entity, then one of the suggested visualizations (best first). The widget lands in the first free spot of the grid.
 */
export function AddWidgetDialog({ opened, onClose, onPick }: { opened: boolean; onClose: () => void; onPick: (pick: WidgetPick) => void }) {
  return (
    <Modal opened={opened} onClose={onClose} title={t('dashbuild.addWidget')} size="xl" data-testid="keel-dashbuild-add-dialog">
      {opened ? <Picker onPick={(p) => { onPick(p); onClose() }} /> : null}
    </Modal>
  )
}

function Picker({ onPick }: { onPick: (pick: WidgetPick) => void }) {
  const meta = useMeta().data
  const available = (s: PickerSource) => (s === 'static' ? true : s === 'alarms' ? hasAlarms(meta) : entitiesFor(meta, s).length > 0)
  const [source, setSource] = useState<PickerSource>(() => SOURCES.find(available) ?? 'static')
  const [entityId, setEntityId] = useState<string | null>(null)
  const [search, setSearch] = useState('')
  const entities = entitiesFor(meta, source)
  const needle = search.trim().toLocaleLowerCase()
  const shown = needle ? entities.filter((e) => e.caption.toLocaleLowerCase().includes(needle)) : entities
  const entity = entities.find((e) => e.id === entityId) ?? (entities.length === 1 ? entities[0] : undefined)
  const needsEntity = source === 'entity' || source === 'telemetry' || source === 'objectSeries'
  const suggestions = suggestWidgets(widgetCatalog(listWidgets()), source)
  return (
    <SimpleGrid cols={{ base: 1, sm: needsEntity ? 3 : 2 }} spacing="md">
      <Stack gap={4}>
        <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('dashbuild.add.step1')}</Text>
        {SOURCES.map((s) => (
          <NavLink key={s} active={s === source} disabled={!available(s)} label={t(`dashbuild.source.${s}`)} description={t(`dashbuild.source.${s}.hint`)}
            leftSection={<SourceIcon source={s} />} onClick={() => { setSource(s); setEntityId(null); setSearch('') }} data-testid={`keel-dashbuild-source-${s}`} />
        ))}
      </Stack>
      {needsEntity ? (
        <Stack gap={4}>
          <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('dashbuild.add.step2')}</Text>
          <TextInput size="xs" leftSection={<IconSearch size={14} />} placeholder={t('dashbuild.search')} value={search} onChange={(e) => setSearch(e.currentTarget.value)} />
          <ScrollArea.Autosize mah={360}>
            {shown.map((e) => (
              <NavLink key={e.id} label={e.caption} active={entity?.id === e.id} onClick={() => setEntityId(e.id)}
                description={source === 'objectSeries' ? (e.series ?? []).map((s) => s.caption).join(', ') : undefined} data-testid="keel-dashbuild-entity" />
            ))}
            {shown.length === 0 ? <Text fz="xs" c="dimmed" p="xs">{t('dashbuild.nothingFound')}</Text> : null}
          </ScrollArea.Autosize>
        </Stack>
      ) : null}
      <Stack gap={4}>
        <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('dashbuild.add.step3')}</Text>
        {needsEntity && !entity ? <Text fz="sm" c="dimmed">{t('dashbuild.add.chooseEntity')}</Text> : (
          <SimpleGrid cols={2} spacing="xs">
            {suggestions.map((entry, i) => (
              <UnstyledButton key={entry.type} onClick={() => onPick({ entry, source, entity })} className="keel-dashbuild-suggestion"
                data-testid="keel-dashbuild-suggestion" data-type={entry.type}
                style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 'var(--mantine-radius-sm)', padding: 8 }}>
                <Group gap={8} wrap="nowrap">
                  <WidgetIcon entry={entry} size={22} />
                  <Stack gap={0} style={{ minWidth: 0 }}>
                    <Text fz="sm" fw={500} truncate>{t(entry.label)}</Text>
                    {i === 0 ? <Badge size="xs" variant="light" tt="none">{t('dashbuild.add.recommended')}</Badge> : null}
                  </Stack>
                </Group>
              </UnstyledButton>
            ))}
          </SimpleGrid>
        )}
      </Stack>
    </SimpleGrid>
  )
}
