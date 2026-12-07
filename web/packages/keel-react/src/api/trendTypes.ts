import type { Criteria } from './criteriaTypes'
import type { Scalar } from './criteriaTypes'
import type { ZoneMode } from './calendarTypes'

/** Aggregate of a trend series (server `TrendAggregate`). */
export type TrendAggregate = 'avg' | 'min' | 'max' | 'sum' | 'count' | 'last'

/** A default chart of a telemetry entity (`[TrendChart]`), trimmed for the caller in /api/meta. */
export interface TrendChartMeta {
  name: string
  caption: string
  /** Plotted numeric members (readable ones only). */
  members: string[]
  aggregate: TrendAggregate
  /** Draw the min/max band around each line. */
  envelope: boolean
  /** One line per value of this member (null: one line, or the member is unreadable). */
  splitBy: string | null
  /** Member holding the id of {@link scopeEntity}: the chart is a panel on that entity's detail view, filtered to the object. */
  scope: string | null
  scopeEntity: string | null
  /** Initial range preset (15m, 1h, 24h, 7d, 30d). */
  defaultRange: string
  /** How lines join readings (time-series properties): `step` holds a value until the next bucket, `none` draws points only. */
  interpolation?: 'linear' | 'step' | 'none'
}

export interface SeriesSpec {
  field: string
  fn: TrendAggregate
}

/** Body of `POST /api/telemetry/{entity}/series`. */
export interface SeriesRequest {
  from: string
  to: string
  /** "auto" (default) or one of 1s 5s 10s 15s 30s 1m 5m 10m 15m 30m 1h 2h 3h 6h 12h 1d 1w 1mo (1w: weeks from the caller's week start);
   * `productionDay` and `shift` for telemetry entities with a business zone. */
  bucket?: string
  /** Target bucket count for "auto" (2..5000, default 300). */
  points?: number
  series: SeriesSpec[]
  splitBy?: string | null
  /** Split keys returned (1..20, default 8); the rest is one "others" series. */
  top?: number
  filter?: Criteria | null
  /** IANA zone of the bucket grid (default: the caller's viewer zone); `1d` / `1w` / `1mo` buckets are local calendar days, weeks and
   * months, 2h–12h buckets start at local wall-clock boundaries. */
  timeZone?: string | null
  /** Zone of the bucket grid by role (business / viewer / tenant / utc); `timeZone` wins. */
  zoneMode?: ZoneMode
}

/** One line group: a split key (or the whole range) with one array entry per bucket; gaps are `null` values and count 0. */
export interface SeriesData {
  key?: Scalar
  other?: boolean
  count: number[]
  /** By label, e.g. "Avg(Value)". */
  values: Record<string, (number | null)[]>
}

export interface SeriesResult {
  bucket: string
  bucketMs: number
  /** Calendar or local-aligned buckets (`1d`, `1w`, `1mo`, 2h–12h): bucket lengths vary (DST, months); use the `t` starts. */
  calendar: boolean
  /** Zone of the buckets; null = per-site buckets (cross-site business mode): label buckets by `dates` / `shifts`. */
  timeZone: string | null
  zoneMode?: ZoneMode
  /** Bucket start dates (`YYYY-MM-DD`) of production-day / shift buckets and of cross-site day / week / month buckets. */
  dates?: string[]
  /** Shift names of shift buckets, parallel to `times` / `dates`. */
  shifts?: string[]
  /** The grid-aligned range actually read (every bucket complete). */
  from: string
  to: string
  /** Bucket starts (epoch ms). */
  times: number[]
  splitBy: string | null
  /** More split keys exist than were returned: their rows are in the `other` series. */
  truncated: boolean
  series: SeriesData[]
}

const FN_LABEL: Record<TrendAggregate, string> = { avg: 'Avg', min: 'Min', max: 'Max', sum: 'Sum', count: 'Count', last: 'Last' }

/** The server's value label of a series spec, e.g. "Avg(Temperature)". */
export const seriesLabel = (spec: SeriesSpec): string => `${FN_LABEL[spec.fn]}(${spec.field})`
