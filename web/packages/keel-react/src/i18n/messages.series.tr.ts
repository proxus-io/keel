import type { seriesEn } from './messages.series.en'

/** Turkish texts of the Series panel, latest-value badges and columns (every key of `seriesEn`). */
export const seriesTr = {
  'series.panelEmpty': 'Okuyabileceğiniz zaman serisi yok.',
  'series.label': '{entity} zaman serileri',
  'series.latest': 'Son değer',
  'series.noData': 'Veri yok',
  'series.at': '{time} itibarıyla',
  'series.rollup': '{relation} üzerinden',
  'series.rollupObjects': '{count} ilişkili nesne',
  'series.rollupTruncated': 'Yalnızca ilk ilişkili nesneler dahil (dağılım sınırı).',
  'series.show': '{series} grafiğini göster',
  'series.sparkline': '{series}, son {range}',
  'series.badge': '{series}: {value}',
  'series.cellAt': 'Okuma zamanı: {time}',
  'series.cellStale': 'Eski: son okuma {time}',
  'series.cellNone': 'Son 24 saatte okuma yok',
  'settings.key.telemetry.staleSeconds': 'Son değerin eskimiş sayılacağı süre (saniye)',
} as const satisfies Record<keyof typeof seriesEn, string>
