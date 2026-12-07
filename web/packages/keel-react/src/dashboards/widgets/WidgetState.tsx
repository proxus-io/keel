// Loading, empty, forbidden and error states shared by every widget (same look everywhere; accessible status texts).

import { Group, Skeleton, Stack, Text, ThemeIcon, Tooltip } from '@mantine/core'
import { IconAlertTriangle, IconDatabaseOff, IconLock } from '@tabler/icons-react'
import type { ComponentType } from 'react'
import { t } from '../../i18n/i18n'
import type { DashboardWidget } from '../model/doc'
import type { QueryResult } from '../model/wire'
import { isEmptyResult, okResults, visibleResults, type OkResult } from '../data/frames'
import type { WidgetRenderProps } from '../registry'

export type SkeletonShape = 'chart' | 'value' | 'table' | 'bars'

export function WidgetSkeleton({ shape }: { shape: SkeletonShape }) {
  return (
    <div className="keel-dash-state" role="status" aria-label={t('common.loading')} data-testid="keel-dash-loading">
      {shape === 'value' ? (
        <Stack gap={8} align="center" w="70%">
          <Skeleton h={40} w="60%" radius="sm" />
          <Skeleton h={14} w="40%" radius="sm" />
        </Stack>
      ) : shape === 'table' ? (
        <Stack gap={8} w="100%" px="xs">
          {[0, 1, 2, 3].map((i) => <Skeleton key={i} h={14} radius="sm" w={`${92 - i * 9}%`} />)}
        </Stack>
      ) : shape === 'bars' ? (
        <Group gap={6} align="flex-end" h="70%" w="100%" px="sm" wrap="nowrap">
          {[55, 80, 40, 95, 65, 30, 75].map((h, i) => <Skeleton key={i} h={`${h}%`} style={{ flex: 1 }} radius="sm" />)}
        </Group>
      ) : (
        <Skeleton h="75%" w="100%" radius="sm" className="keel-dash-skeleton-chart" />
      )}
    </div>
  )
}

function StateMessage({ icon: Icon, color, text, detail, testId }: { icon: ComponentType<{ size?: number }>; color: string; text: string; detail?: string; testId: string }) {
  return (
    <div className="keel-dash-state" role="status" data-testid={testId}>
      <Stack gap={6} align="center" maw={320} px="sm">
        <ThemeIcon variant="light" color={color} radius="xl" size="lg" aria-hidden>
          <Icon size={18} />
        </ThemeIcon>
        <Text fz="sm" c="dimmed" ta="center" lh={1.3}>{text}</Text>
        {detail ? (
          <Tooltip label={detail} multiline maw={360} withinPortal>
            <Text fz="xs" c="dimmed" ta="center" lineClamp={2} style={{ cursor: 'help' }}>{detail}</Text>
          </Tooltip>
        ) : null}
      </Stack>
    </div>
  )
}

export const WidgetForbidden = () => <StateMessage icon={IconLock} color="gray" text={t('dashview.forbidden')} testId="keel-dash-forbidden" />

export const WidgetEmpty = ({ text }: { text?: string }) => (
  <StateMessage icon={IconDatabaseOff} color="gray" text={text ?? t('dashview.noData')} testId="keel-dash-empty" />
)

export const WidgetError = ({ message }: { message?: string }) => (
  <StateMessage icon={IconAlertTriangle} color="red" text={t('dashview.error')} detail={message} testId="keel-dash-error" />
)

export type DataState =
  | { kind: 'loading' }
  | { kind: 'forbidden' }
  | { kind: 'error'; message: string }
  | { kind: 'empty' }
  | { kind: 'ok'; results: OkResult[]; partialError?: string }

/** What a data widget shows for its results: loading, forbidden (every visible query), error (no query succeeded), empty or data. */
export const dataStateOf = (widget: DashboardWidget, results: readonly QueryResult[] | undefined): DataState => {
  if (!results) return { kind: 'loading' }
  const visible = visibleResults(widget, results)
  if (visible.length === 0) return (widget.queries ?? []).length === 0 ? { kind: 'empty' } : { kind: 'loading' }
  const ok = okResults(visible)
  const errors = visible.filter((r): r is Extract<QueryResult, { status: 'error' }> => r.status === 'error')
  if (ok.length === 0) {
    if (errors.length > 0) return { kind: 'error', message: errors.map((e) => e.message).join(' · ') }
    return { kind: 'forbidden' }
  }
  if (isEmptyResult(ok)) return { kind: 'empty' }
  return { kind: 'ok', results: ok, ...(errors.length ? { partialError: errors.map((e) => e.message).join(' · ') } : {}) }
}

/**
 * Wraps a data widget: loading skeleton, forbidden stub, error and empty states are handled here; `Body` renders only data
 * (`results` = the visible ok results).
 */
export function withDataStates(Body: ComponentType<WidgetRenderProps & { ok: OkResult[] }>, shape: SkeletonShape): ComponentType<WidgetRenderProps> {
  function DataWidget(props: WidgetRenderProps) {
    const state = dataStateOf(props.widget, props.results)
    switch (state.kind) {
      case 'loading':
        return <WidgetSkeleton shape={shape} />
      case 'forbidden':
        return <WidgetForbidden />
      case 'error':
        return <WidgetError message={state.message} />
      case 'empty':
        return <WidgetEmpty />
      case 'ok':
        return <Body {...props} ok={state.results} />
    }
  }
  DataWidget.displayName = `DataWidget(${Body.displayName ?? Body.name})`
  return DataWidget
}
