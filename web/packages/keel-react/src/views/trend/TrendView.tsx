import { ActionIcon, Alert, Badge, Group, Loader, Paper, SegmentedControl, Select, Stack, Switch, Text, Tooltip } from '@mantine/core'
import { IconChevronLeft, IconChevronRight, IconFileTypeCsv, IconZoomReset } from '@tabler/icons-react'
import { useState } from 'react'
import type { Criteria, EntityMeta } from '../../api/types'
import type { TrendChartMeta } from '../../api/trendTypes'
import type { ZoneMode } from '../../api/calendarTypes'
import { useMeta } from '../../api/hooks'
import { zoneSuffix } from '../../calendar/siteTime'
import { saveBlob } from '../../editors/files'
import { ZonedDateTimePicker } from '../../editors/ZonedDateTimePicker'
import { instantToWall } from '../../i18n/zone'
import { currentTimeZone, t } from '../../i18n/i18n'
import { useUiSettings } from '../../settings/SettingsProvider'
import { ProblemAlert } from '../common/ProblemAlert'
import { TrendChart } from './TrendChart'
import {
  TREND_PRESETS, browserTimeZone, chartSpecs, chartsOf, initialPreset, panWindow, presetWindow, shapeTrend, trendCsv, zoomWindow,
  type TrendWindow,
} from './trendModel'
import { useSeries, type SeriesBase, type SeriesSource } from './useSeries'
import { bucketChoices, displayZone, hasBusinessZone, seriesZone, useZoneMode } from './zoneMode'
import { ZoneModeSwitch, ZoneSuffix } from './ZoneModeSwitch'

export interface TrendViewProps {
  /** The telemetry entity. */
  entity: EntityMeta
  /** Charts to offer (default: the entity's `trendCharts`, else a chart of its numeric members). */
  charts?: TrendChartMeta[]
  /** Extra criteria (the list's filters, or the scope object on a detail panel). */
  filter?: Criteria | null
  height?: number
  /** Show the chart caption as a heading (detail panels with several charts). */
  title?: boolean
  /** Initial range preset (`24h`, `7d`…; dashboards); default: the user's trend range setting, else the chart's default. */
  range?: string
  /** A fixed initial range instead of the preset (e.g. the time around an alarm). */
  initialWindow?: TrendWindow
  /** Read the series elsewhere (default: `POST /api/telemetry/{entity}/series`). */
  source?: SeriesSource
  /**
   * Zone mode set by the host (a dashboard's switch); absent: entities with a business zone get their own "Plant time / My time / UTC"
   * switch (remembered per entity).
   */
  zoneMode?: ZoneMode
  /** Initial bucket (`auto`, or `productionDay` / `shift` for entities with a business zone). */
  bucket?: string
}

/**
 * A trend view of a telemetry entity: range presets and a custom range (the time zone shown), brush zoom with reset, pan, legend
 * toggles, live mode (refreshed by the live telemetry stream when the server streams it, else polling every `telemetry.livePollSeconds`) and CSV export of the shown series. Buckets are chosen by the server
 * (about 300 per range); empty buckets stay gaps.
 */
export function TrendView({ entity, charts: given, filter = null, height, title = false, range, initialWindow, source, zoneMode, bucket: initialBucket }: TrendViewProps) {
  const ui = useUiSettings()
  const meta = useMeta()
  const business = hasBusinessZone(entity)
  const [ownMode, setOwnMode] = useZoneMode(`trend:${entity.id}`)
  const mode = zoneMode ?? ownMode
  const buckets = bucketChoices(entity)
  const [bucket, setBucket] = useState(() => (initialBucket && buckets.includes(initialBucket) ? initialBucket : 'auto'))
  const charts = given ?? chartsOf(entity)
  const [chartName, setChartName] = useState<string | null>(null)
  const chart = charts.find((c) => c.name === chartName) ?? charts[0] ?? null
  const [win, setWin] = useState<TrendWindow>(() => initialWindow ?? presetWindow(range && TREND_PRESETS.some((p) => p.id === range) ? range : initialPreset(ui.trendRange, chart)))
  const [base, setBase] = useState<TrendWindow | null>(null)
  const [live, setLive] = useState(false)
  const viewer = currentTimeZone() ?? browserTimeZone()
  const request: SeriesBase = {
    bucket,
    points: 300,
    series: chart ? chartSpecs(chart) : [],
    splitBy: chart?.splitBy ?? null,
    top: 8,
    filter,
    ...seriesZone(entity, mode, viewer),
  }
  const series = useSeries(entity.id, request, win, live, ui.trendLivePoll, chart !== null, source)
  // Times are shown (and custom ranges typed) in the displayed zone: the viewer's, UTC or the plant's; null = every site its own.
  const tenant = meta.data?.tenantTimeZone
  const shown = business ? displayZone(mode, viewer, series.data, tenant) : viewer
  const zone = shown ?? tenant ?? viewer
  const suffix = business ? zoneSuffix(shown, viewer) : null
  if (!chart) return <Text c="dimmed" fz="sm" data-testid="keel-trend-empty">{t('trend.panelEmpty')}</Text>

  const setPreset = (preset: string) => {
    setBase(null)
    setWin(presetWindow(preset))
  }
  const fixed = (next: TrendWindow) => {
    setBase((b) => b ?? win)
    setLive(false)
    setWin(next)
  }
  const result = series.data
  const data = result ? shapeTrend(result, chart, entity) : null
  const exportCsv = () => {
    if (!result) return
    const w = instantToWall(Date.parse(result.from), zone)
    const stamp = `${w.year}${String(w.month).padStart(2, '0')}${String(w.day).padStart(2, '0')}-${String(w.hour).padStart(2, '0')}${String(w.minute).padStart(2, '0')}`
    const name = `${entity.caption}-${chart.name}-${stamp}.csv`.replace(/[^\w.-]+/g, '_')
    saveBlob(new Blob(['﻿' + trendCsv(result, request.series)], { type: 'text/csv;charset=utf-8' }), name)
  }

  return (
    <Paper withBorder p="xs" radius="sm" data-testid="keel-trend" aria-busy={series.isFetching}>
      <Stack gap="xs">
        <Group gap="xs" wrap="wrap" justify="space-between">
          <Group gap="xs" wrap="wrap">
            {title ? <Text fw={600} fz="sm">{chart.caption}</Text> : null}
            {charts.length > 1 ? (
              <Select size="xs" w={180} aria-label={t('trend.chart')} data={charts.map((c) => ({ value: c.name, label: c.caption }))}
                value={chart.name} onChange={(v) => setChartName(v)} allowDeselect={false} data-testid="keel-trend-select" />
            ) : null}
            <SegmentedControl size="xs" aria-label={t('trend.range')} data-testid="keel-trend-range"
              data={[...TREND_PRESETS.map((p) => ({ value: p.id, label: t(`trend.preset.${p.id}`) })), { value: 'custom', label: t('trend.custom') }]}
              value={win.preset ?? 'custom'}
              onChange={(v) => (v === 'custom' ? fixed({ ...win, preset: null }) : setPreset(v))} />
            {business && zoneMode === undefined ? <ZoneModeSwitch value={mode} onChange={setOwnMode} /> : null}
            {buckets.length > 1 ? (
              <Select size="xs" w={140} aria-label={t('trend.bucketLabel')} data-testid="keel-trend-bucket" allowDeselect={false}
                data={buckets.map((b) => ({ value: b, label: t(`trend.bucketChoice.${b}`) }))} value={bucket} onChange={(v) => { if (v) setBucket(v) }} />
            ) : null}
            {win.preset === null ? (
              <Group gap={4}>
                <ZonedDateTimePicker size="xs" w={170} zone={zone} aria-label={t('trend.from')} instant={win.from}
                  onInstant={(v) => { if (v !== null && v < win.to) fixed({ preset: null, from: v, to: win.to }) }} />
                <ZonedDateTimePicker size="xs" w={170} zone={zone} aria-label={t('trend.to')} instant={win.to}
                  onInstant={(v) => { if (v !== null && v > win.from) fixed({ preset: null, from: win.from, to: v }) }} />
                <ZoneSuffix suffix={suffix} />
              </Group>
            ) : null}
          </Group>
          <Group gap={4} wrap="nowrap">
            <Badge variant="default" size="sm" data-testid="keel-trend-tz" styles={{ root: { textTransform: 'none' } }}>
              {t('trend.timeZone', { zone: shown ?? t('zoneMode.perSite') })}
            </Badge>
            {win.preset !== null ? <ZoneSuffix suffix={suffix} /> : null}
            {result ? <Badge variant="default" size="sm" styles={{ root: { textTransform: 'none' } }}>{t('trend.bucket', { bucket: result.bucket })}</Badge> : null}
            <Tooltip label={t('trend.panBack')}>
              <ActionIcon variant="subtle" size="sm" aria-label={t('trend.panBack')} onClick={() => fixed(panWindow(win, -1))}><IconChevronLeft size={16} /></ActionIcon>
            </Tooltip>
            <Tooltip label={t('trend.panForward')}>
              <ActionIcon variant="subtle" size="sm" aria-label={t('trend.panForward')} onClick={() => fixed(panWindow(win, 1))}><IconChevronRight size={16} /></ActionIcon>
            </Tooltip>
            <Tooltip label={t('trend.resetZoom')}>
              <ActionIcon variant="subtle" size="sm" aria-label={t('trend.resetZoom')} data-testid="keel-trend-reset" disabled={base === null}
                onClick={() => { if (base) setWin(base); setBase(null) }}><IconZoomReset size={16} /></ActionIcon>
            </Tooltip>
            <Tooltip label={t('trend.liveHint', { seconds: ui.trendLivePoll })}>
              <Switch size="xs" label={t('trend.live')} checked={live && win.preset !== null} disabled={win.preset === null}
                onChange={(e) => setLive(e.currentTarget.checked)} data-testid="keel-trend-live" />
            </Tooltip>
            <Tooltip label={t('trend.csv')}>
              <ActionIcon variant="subtle" size="sm" aria-label={t('trend.csv')} data-testid="keel-trend-csv" disabled={!result} onClick={exportCsv}>
                <IconFileTypeCsv size={16} />
              </ActionIcon>
            </Tooltip>
          </Group>
        </Group>
        {series.isError ? (
          <div data-testid="keel-trend-error"><ProblemAlert error={series.error} onRetry={() => void series.refetch()} /></div>
        ) : !result || !data ? (
          <Group h={height ?? 300} justify="center" data-testid="keel-trend-loading"><Loader size="sm" aria-label={t('trend.loading')} /></Group>
        ) : data.empty ? (
          <Text c="dimmed" fz="sm" ta="center" py="xl" data-testid="keel-trend-empty">{t('trend.empty')}</Text>
        ) : (
          <>
            {result.truncated ? (
              <Alert variant="light" p={6} data-demo-info="" fz="xs" data-testid="keel-trend-truncated">
                {t('trend.truncated', { count: request.top ?? 8 })}
              </Alert>
            ) : null}
            <TrendChart entity={entity} chart={chart} result={result} data={data} height={height} zoneSuffix={suffix}
              onZoom={(a, b) => { const z = zoomWindow(a, b, result.bucketMs); if (z) fixed(z) }} />
            <Text fz="xs" c="dimmed">{t('trend.zoomHint')}</Text>
          </>
        )}
      </Stack>
    </Paper>
  )
}
