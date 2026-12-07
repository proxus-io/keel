import {
  IconAlarm, IconBulb, IconChartBar, IconChartBarPopular, IconChartLine, IconChartPie, IconClock, IconDatabase, IconGauge, IconLayoutDashboard,
  IconLink, IconList, IconMarkdown, IconNumber, IconPhoto, IconTable, IconTimeline, IconActivity, IconCpu, IconAlertTriangle, IconTypography,
} from '@tabler/icons-react'
import type { ComponentType } from 'react'
import type { PickerSource } from './model/catalog'
import type { CatalogEntry } from './model/catalog'

const ICONS: Record<string, ComponentType<{ size?: number }>> = {
  timeseries: IconChartLine,
  stat: IconNumber,
  gauge: IconGauge,
  bargauge: IconChartBarPopular,
  state: IconBulb,
  statetimeline: IconTimeline,
  bar: IconChartBar,
  pie: IconChartPie,
  table: IconTable,
  list: IconList,
  alarms: IconAlarm,
  markdown: IconMarkdown,
  image: IconPhoto,
  links: IconLink,
  clock: IconClock,
}

/** Icon of a widget kind: the registered definition's, else the built-in one. */
export function WidgetIcon({ entry, type, size = 18 }: { entry?: CatalogEntry; type?: string; size?: number }) {
  const Icon = entry?.definition?.icon ?? ICONS[entry?.type ?? type ?? ''] ?? IconLayoutDashboard
  return <Icon size={size} />
}

const SOURCE_ICONS: Record<PickerSource, ComponentType<{ size?: number }>> = {
  entity: IconDatabase,
  telemetry: IconActivity,
  objectSeries: IconCpu,
  alarms: IconAlertTriangle,
  static: IconTypography,
}

export function SourceIcon({ source, size = 20 }: { source: PickerSource; size?: number }) {
  const Icon = SOURCE_ICONS[source]
  return <Icon size={size} />
}
