// Time tokens offered by the builder (dashboard range, quick ranges, widget overrides) and their captions.

import { t } from '../../i18n/i18n'

export const RELATIVE_TOKENS = ['now-5m', 'now-15m', 'now-30m', 'now-1h', 'now-3h', 'now-6h', 'now-12h', 'now-24h', 'now-2d', 'now-7d', 'now-30d', 'now-90d']
export const PERIOD_TOKENS = [
  'today', 'yesterday', 'thisWeek', 'lastWeek', 'thisMonth', 'lastMonth', 'thisQuarter', 'thisYear', 'thisShift', 'lastShift', 'productionDay', 'lastProductionDay',
]
export const REFRESH_SECONDS = [0, 5, 10, 30, 60, 300, 900, 3600]
export const ZONE_MODES = ['business', 'viewer', 'tenant', 'utc']

const RELATIVE = /^now-(\d+)([smhdwMy])$/

const capitalize = (s: string) => (s ? s.charAt(0).toLocaleUpperCase() + s.slice(1) : s)

/** "Last 6 hours", "Today", "This shift"; unknown tokens as they are. */
export const rangeLabel = (token: string): string => {
  const m = RELATIVE.exec(token)
  if (m) return t('dashbuild.range.last', { n: Number(m[1]), unit: t(`dashbuild.unit.${m[2] === 'M' ? 'mo' : m[2]}`) })
  if (token === 'now') return t('dashbuild.range.now')
  if (PERIOD_TOKENS.includes(token)) return capitalize(t(`filter.period.${token}`))
  return token
}

/** Valid range tokens: now, now-<n><unit>, a period token or an ISO instant. */
export const isRangeToken = (token: string): boolean =>
  token === 'now' || RELATIVE.test(token) || PERIOD_TOKENS.includes(token) || !Number.isNaN(Date.parse(token))

export const rangeOptions = () => [
  { group: t('dashbuild.range.relative'), items: RELATIVE_TOKENS.map((v) => ({ value: v, label: rangeLabel(v) })) },
  { group: t('dashbuild.range.periods'), items: PERIOD_TOKENS.map((v) => ({ value: v, label: rangeLabel(v) })) },
]

export const refreshLabel = (seconds: number): string =>
  seconds === 0 ? t('dashbuild.refresh.off') : seconds < 60 ? t('dashbuild.refresh.seconds', { n: seconds }) : t('dashbuild.refresh.minutes', { n: seconds / 60 })

export const zoneLabel = (zone: string): string => (ZONE_MODES.includes(zone) ? t(`dashbuild.zone.${zone}`) : zone)

/** IANA zones of the runtime (empty when the runtime cannot list them). */
export const ianaZones = (): string[] => {
  try {
    return Intl.supportedValuesOf('timeZone')
  } catch {
    return []
  }
}
