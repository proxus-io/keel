/** English texts of the Series panel, latest-value badges and columns (time-series properties); merged into `en`. */
export const seriesEn = {
  'series.panelEmpty': 'No time series you can read.',
  'series.label': 'Time series of {entity}',
  'series.latest': 'Latest',
  'series.noData': 'No data',
  'series.at': 'at {time}',
  'series.rollup': 'Over {relation}',
  'series.rollupObjects': '{count} related objects',
  'series.rollupTruncated': 'Only the first related objects are included (fan-out limit).',
  'series.show': 'Show {series} chart',
  'series.sparkline': '{series}, last {range}',
  'series.badge': '{series}: {value}',
  'series.cellAt': 'Reading at {time}',
  'series.cellStale': 'Stale: last reading at {time}',
  'series.cellNone': 'No reading in the last 24 hours',
  'settings.key.telemetry.staleSeconds': 'Latest value is stale after (seconds)',
} as const
