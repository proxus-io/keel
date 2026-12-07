// The viewer's top bar: folder breadcrumb, title and description, time range, refresh / live, kiosk button and host actions;
// below it the variables bar and the cross-filter chips.

import { ActionIcon, Badge, Breadcrumbs, CloseButton, Group, Text, Title, Tooltip } from '@mantine/core'
import { IconDeviceTv, IconFilter } from '@tabler/icons-react'
import type { ReactNode } from 'react'
import { t } from '../../i18n/i18n'
import { localText } from '../format/fieldConfig'
import type { CrossFilter } from '../data/requests'
import type { DashboardDoc } from '../model/doc'
import { RefreshPicker, TimeRangeControl, type PickedTime } from './TimeRangeControl'

export function CrossFilterChip({ filter, label, onClear }: { filter: CrossFilter; label: string; onClear: () => void }) {
  const value = filter.value === null || filter.value === undefined ? t('common.empty') : String(filter.value)
  return (
    <Badge size="lg" variant="light" radius="sm" tt="none" leftSection={<IconFilter size={12} />} className="keel-dash-chip" data-testid="keel-dash-crossfilter"
      rightSection={<CloseButton size="xs" onClick={onClear} aria-label={t('dashview.crossFilter.clear')} />}>
      {label}: <b>{value}</b>
    </Badge>
  )
}

export function DashboardHeader({ doc, time, onTime, refresh, onRefresh, onRefreshNow, refreshing, live, business, onKiosk, actions }: {
  doc: DashboardDoc
  time: PickedTime
  onTime: (time: PickedTime) => void
  refresh: number
  onRefresh: (seconds: number) => void
  onRefreshNow: () => void
  refreshing: boolean
  live: boolean
  business: boolean
  onKiosk: () => void
  actions?: ReactNode
}) {
  const folder = (doc.folder ?? '').split('/').filter(Boolean)
  const description = localText(doc.description)
  return (
    <Group justify="space-between" align="flex-start" wrap="wrap" gap="sm" className="keel-dash-header" data-testid="keel-dash-header">
      <div className="keel-dash-heading">
        {folder.length > 0 ? (
          <Breadcrumbs separatorMargin={4} className="keel-dash-breadcrumb" aria-label={t('dashview.folder')}>
            {folder.map((f, i) => <Text key={i} fz="xs" c="dimmed">{f}</Text>)}
          </Breadcrumbs>
        ) : null}
        <Title order={2} className="keel-dash-title" data-testid="keel-dash-title">{localText(doc.title) || t('dashview.untitled')}</Title>
        {description ? <Text fz="sm" c="dimmed" lineClamp={2}>{description}</Text> : null}
      </div>
      <Group gap={6} wrap="wrap" justify="flex-end" className="keel-dash-toolbar">
        {actions}
        <TimeRangeControl time={time} docTime={doc.time} onChange={onTime} business={business} />
        <RefreshPicker value={refresh} onChange={onRefresh} live={live} onRefresh={onRefreshNow} refreshing={refreshing} />
        <Tooltip label={t('dashview.kiosk.enter')}>
          <ActionIcon variant="default" size={30} onClick={onKiosk} aria-label={t('dashview.kiosk.enter')} data-testid="keel-dash-kiosk">
            <IconDeviceTv size={16} />
          </ActionIcon>
        </Tooltip>
      </Group>
    </Group>
  )
}
