// One widget on the canvas: card chrome (title, description, time badge, status, menu), lazy data (viewport), live merge, the
// registered component at the measured size, "view data" and full screen.

import { ActionIcon, Badge, Box, Loader, Menu, Modal, Text, Tooltip } from '@mantine/core'
import { IconAlertTriangle, IconClockHour3, IconDots, IconDownload, IconGripVertical, IconInfoCircle, IconMaximize, IconPointer, IconTable } from '@tabler/icons-react'
import { useMemo, useState, type ReactNode } from 'react'
import { t } from '../../i18n/i18n'
import { effectiveZone } from '../../i18n/zone'
import { useMeta } from '../../api/hooks'
import { frameToCsv } from '../data/frames'
import { withEnumCaptions } from '../data/enumCaptions'
import { mergeLiveResults, useLiveVersion, useWidgetLive } from '../data/live'
import { processResults } from '../data/pipeline'
import { useDashboardRuntime } from '../data/runtime'
import { useDashboardQuery, useInView } from '../data/useDashboardQuery'
import { localText } from '../format/fieldConfig'
import type { DashboardWidget } from '../model/doc'
import type { QueryResult } from '../model/wire'
import { getWidget, type WidgetRenderProps } from '../registry'
import { WidgetForbidden } from '../widgets/WidgetState'
import { DataTableModal, csvFileName, downloadText } from './DataTableModal'
import { approxRange, isRelativeRange } from './layout'
import { LiveDot } from './LiveDot'
import { useElementSize } from './useElementSize'

export interface WidgetFrameProps {
  id: string
  widget: DashboardWidget
  /** The viewer cannot read this widget (no queries run). */
  hidden?: boolean
  editable?: boolean
  selected?: boolean
  onSelect?: (id: string) => void
}

const timeBadge = (time: NonNullable<DashboardWidget['time']>): string => {
  const quick = t(`dashview.range.${time.from}`)
  return quick !== `dashview.range.${time.from}` && !time.to ? quick : `${time.from} → ${time.to ?? 'now'}`
}

/** Renders the registered component of `widget` into the measured box. */
function WidgetBody({ id, widget, results, time, width, height }: { id: string; widget: DashboardWidget; results: QueryResult[] | undefined; time: WidgetRenderProps['time']; width: number; height: number }) {
  const runtime = useDashboardRuntime()
  const def = getWidget(widget.type)
  if (!def) return <Text c="dimmed" fz="sm" p="sm">{t('dashview.unknownType', { type: widget.type })}</Text>
  if (width <= 0 || height <= 0) return null
  const Component = def.Component
  return (
    <Component id={id} widget={widget} results={results} time={time} width={width} height={height} editing={runtime.editing}
      onCrossFilter={runtime.setCrossFilter ? (f) => runtime.setCrossFilter?.(f ? { ...f, source: id } : null) : undefined}
      onTimeChange={runtime.setTime} />
  )
}

function Sized({ children }: { children: (size: { width: number; height: number }) => ReactNode }) {
  const size = useElementSize<HTMLDivElement>()
  return <div ref={size.ref} className="keel-dash-body">{children({ width: size.width, height: size.height })}</div>
}

export function WidgetFrame({ id, widget, hidden, editable, selected, onSelect }: WidgetFrameProps) {
  const runtime = useDashboardRuntime()
  const view = useInView<HTMLDivElement>()
  const body = useElementSize<HTMLDivElement>()
  const [modal, setModal] = useState<'data' | 'full' | null>(null)
  const needsData = !hidden && (widget.queries ?? []).length > 0 && !!getWidget(widget.type) && !['list', 'alarms'].includes(widget.type)
  const data = useDashboardQuery(id, widget, body.width, view.seen && needsData)
  const feed = useWidgetLive(id, widget, data.results, runtime.variables, view.visible && !runtime.editing && needsData, data.refetch)
  const version = useLiveVersion(feed)
  const [mountedAt] = useState(() => Date.now())
  const approx = approxRange(widget.time ?? runtime.time, data.updatedAt || mountedAt)
  const resolved: WidgetRenderProps['time'] = data.time && !widget.time
    ? data.time
    : { from: new Date(approx.from).toISOString(), to: new Date(approx.to).toISOString(), zone: data.time?.zone ?? effectiveZone(runtime.time.zone) }
  const windowMs = isRelativeRange(widget.time ?? runtime.time) ? Date.parse(resolved.to) - Date.parse(resolved.from) : undefined
  const meta = useMeta().data
  const merged = needsData ? withEnumCaptions(mergeLiveResults(data.results, feed, windowMs, version), meta) : undefined
  // Expression queries, hidden queries dropped, transformations: what the renderer, the data table and CSV export see.
  const processed = useMemo(() => (merged ? processResults(widget, merged) : { results: [], issues: [] }), [widget, merged])
  const results = processed.results ?? []
  const issues = processed.issues
  const title = localText(widget.title)
  const description = localText(widget.description)
  const partial = (data.results ? results : []).filter((r): r is Extract<QueryResult, { status: 'error' }> => r.status === 'error')
  const ok = (data.results ? results : []).filter((r) => r.status === 'ok')
  const problems = [
    ...(ok.length > 0 ? partial.map((p) => `${p.ref}: ${p.message}`) : []),
    ...issues.map((i) => t('dashexpr.issue.item', { index: i.index + 1, message: i.message })),
  ]
  const live = feed !== null && view.visible && !runtime.editing
  const chromeless = !title && !editable && !description && ['markdown', 'image', 'clock', 'links'].includes(widget.type)

  return (
    <div ref={view.ref} className="keel-dash-card" data-selected={selected || undefined} data-editable={editable || undefined} data-widget={id}
      data-type={widget.type} data-chromeless={chromeless || undefined} data-testid="keel-dash-widget"
      onClick={editable && onSelect ? () => onSelect(id) : undefined} role="region" aria-label={title || t(`dashview.widget.${widget.type}`)}>
      {chromeless ? null : (
        <div className="keel-dash-card-header">
          {editable ? <IconGripVertical size={14} className="keel-dash-drag" aria-label={t('dashview.dragHandle')} /> : null}
          <Text component="h3" className="keel-dash-card-title" title={title}>{title}</Text>
          {description ? (
            <Tooltip label={description} multiline maw={320} withinPortal>
              <IconInfoCircle size={14} className="keel-dash-card-icon" aria-label={description} tabIndex={0} />
            </Tooltip>
          ) : null}
          <div className="keel-dash-card-tools">
            {problems.length > 0 ? (
              <Tooltip label={problems.join('\n')} multiline withinPortal>
                <IconAlertTriangle size={14} color="var(--mantine-color-orange-filled)" aria-label={partial.length > 0 && ok.length > 0 ? t('dashview.partialError') : t('dashexpr.issue.title')}
                  tabIndex={0} data-testid="keel-dash-widget-problems" />
              </Tooltip>
            ) : null}
            {widget.time ? (
              <Badge size="xs" variant="light" color="gray" radius="sm" leftSection={<IconClockHour3 size={10} />} tt="none" data-testid="keel-dash-time-badge">
                {timeBadge(widget.time)}
              </Badge>
            ) : null}
            {data.fetching && !data.loading ? <Loader size={10} type="oval" aria-label={t('dashview.refreshing')} /> : null}
            <Menu position="bottom-end" withinPortal shadow="md">
              <Menu.Target>
                <ActionIcon variant="subtle" color="gray" size="sm" className="keel-dash-menu" aria-label={t('dashview.menu.label')} onClick={(e) => e.stopPropagation()}
                  data-testid="keel-dash-widget-menu">
                  <IconDots size={14} />
                </ActionIcon>
              </Menu.Target>
              <Menu.Dropdown onClick={(e) => e.stopPropagation()}>
                {needsData ? <Menu.Item leftSection={<IconTable size={14} />} onClick={() => setModal('data')}>{t('dashview.menu.data')}</Menu.Item> : null}
                {needsData ? ok.map((r) => (
                  <Menu.Item key={r.ref} leftSection={<IconDownload size={14} />}
                    onClick={() => r.status === 'ok' && downloadText(csvFileName(title, r.ref), frameToCsv(r.frame))}>
                    {ok.length > 1 ? t('dashview.menu.csvOf', { ref: r.ref }) : t('dashview.menu.csv')}
                  </Menu.Item>
                )) : null}
                <Menu.Item leftSection={<IconMaximize size={14} />} onClick={() => setModal('full')}>{t('dashview.menu.full')}</Menu.Item>
                {editable && onSelect ? <Menu.Item leftSection={<IconPointer size={14} />} onClick={() => onSelect(id)}>{t('dashview.menu.select')}</Menu.Item> : null}
              </Menu.Dropdown>
            </Menu>
            {live && feed ? <LiveDot feed={feed} fallbackAt={data.updatedAt} /> : null}
          </div>
        </div>
      )}
      <Box ref={body.ref} className="keel-dash-body" data-loading={data.loading || undefined}>
        {hidden ? <WidgetForbidden /> : (
          <WidgetBody id={id} widget={widget} results={needsData ? (data.error && !data.results ? errorResults(widget, data.error) : results) : []}
            time={resolved} width={body.width} height={body.height} />
        )}
      </Box>
      {modal === 'data' ? <DataTableModal opened onClose={() => setModal(null)} title={title} results={results} /> : null}
      {modal === 'full' ? (
        <Modal opened onClose={() => setModal(null)} fullScreen title={title} classNames={{ body: 'keel-dash-full-body' }} data-testid="keel-dash-fullscreen">
          <Sized>{(size) => <WidgetBody id={id} widget={widget} results={results} time={resolved} width={size.width} height={size.height} />}</Sized>
        </Modal>
      ) : null}
    </div>
  )
}

/** A failed request shown as per-query errors (the widget's error state). */
const errorResults = (widget: DashboardWidget, error: unknown): QueryResult[] =>
  (widget.queries ?? []).map((q) => ({ widget: '', ref: q.ref, status: 'error', code: 'request', message: error instanceof Error ? error.message : String(error) }))
