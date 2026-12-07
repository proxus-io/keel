// Wire types of dashboards (`meta.dashboards`) and attachments (`entity.attachments`, /api/data/{entity}/{id}/attachments).
import type { Criteria } from './criteriaTypes'

export type DashboardAggregate = 'count' | 'sum' | 'avg' | 'min' | 'max'
export type DashboardChartKind = 'bar' | 'line' | 'pie' | 'donut'

interface WidgetBase {
  id: string
  caption: string
  /** Columns of the 12-column grid on wide screens (phones use the full width). */
  span: number
}

export interface KpiWidgetMeta extends WidgetBase {
  kind: 'kpi'
  entity: string
  aggregate: DashboardAggregate
  member?: string
  filter?: Criteria
  /**
   * Compare against the previous period on `member` (a date / date-time): rolling `days` (the last `days` days against the `days`
   * days before), or a calendar `period` (this day / week / month / quarter / year so far against the whole previous one, cut in the
   * viewer's zone by the server; `timeZone` anchors it in a fixed zone instead).
   */
  compare?: { member: string; days?: number; period?: KpiPeriod; timeZone?: string }
}

/** Calendar period of a KPI comparison. */
export type KpiPeriod = 'day' | 'week' | 'month' | 'quarter' | 'year'

export interface ChartWidgetMeta extends WidgetBase {
  kind: 'chart'
  entity: string
  groupBy: string
  chart: DashboardChartKind
  aggregate: DashboardAggregate
  member?: string
  top: number
  filter?: Criteria
}

export interface ListWidgetMeta extends WidgetBase {
  kind: 'list'
  entity: string
  /** A named list view id (its columns); absent = the entity's default list view. */
  view?: string
  sort?: { field: string; desc: boolean }
  take: number
  filter?: Criteria
}

export interface TrendWidgetMeta extends WidgetBase {
  kind: 'trend'
  entity: string
  /** A `trendCharts` name of the telemetry entity. */
  chart: string
  range: string
  /** Bucket of the series (`auto` when absent; `productionDay` / `shift` for entities with a business zone). */
  bucket?: string
}

export interface TextWidgetMeta extends WidgetBase {
  kind: 'text'
  /** Markdown, rendered without raw HTML. */
  markdown: string
}

export type DashboardWidgetMeta = KpiWidgetMeta | ChartWidgetMeta | ListWidgetMeta | TrendWidgetMeta | TextWidgetMeta

export interface DashboardMeta {
  id: string
  caption: string
  navigationGroup?: string
  navigationCaption?: string
  order: number
  /** Reload every widget this often (0: on live changes only). */
  refreshSeconds: number
  widgets: DashboardWidgetMeta[]
}

/** `entity.attachments`: limits and whether the caller may add / remove at all (the object decides too: see {@link AttachmentList}). */
export interface AttachmentsMeta {
  canChange: boolean
  maxBytes: number
  maxCount: number
  /** Accepted content types and extensions (empty: any file). */
  accept: string[]
}

export interface AttachmentItem {
  id: string
  fileName: string
  /** Sniffed from the bytes on upload (never the client's claim). */
  contentType: string
  size: number
  sha256: string
  createdAt: string
  createdBy: { id: string; name: string }
}

/** GET /api/data/{entity}/{id}/attachments. `canChange`: the caller may write this object (add / remove). */
export interface AttachmentList extends AttachmentsMeta {
  items: AttachmentItem[]
}
