import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useSyncExternalStore } from 'react'
import { useMeta } from '../api/hooks'
import { keelKeys } from '../api/hooks'
import type { MetaDocument } from '../api/types'
import { useKeel } from '../context'
import { connectLive, type LiveEvent, type LiveStatus } from './connect'
import { publishAlarm } from '../alarms/alarmBus'
import { alarmKeys } from '../alarms/alarmHooks'
import { applyInvalidation, cachedVersionOf, planInvalidation } from './invalidate'
import { telemetryStreams } from './telemetry'

/** Events arriving within this window are applied together (one refetch per query). */
export const LIVE_DEBOUNCE_MS = 300

let currentStatus: LiveStatus = 'off'
const listeners = new Set<() => void>()
const setStatus = (status: LiveStatus) => {
  if (status === currentStatus) return
  currentStatus = status
  for (const l of listeners) l()
}
const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/** The state of the change-notification stream (`off` when the server has none or it is disabled). */
export const useLiveStatus = (): LiveStatus => useSyncExternalStore(subscribe, () => currentStatus, () => 'off')

/**
 * Keeps the React Query cache in sync with other users' changes (GET /api/events): mounted by KeelProvider when the server announces
 * `meta.live.enabled` and the provider's `live` prop is not false. One stream per provider; events are debounced and planned with
 * {@link planInvalidation} (dirty forms are notified, never refetched). Never receives data: queries refetch through the secured API.
 */
export function LiveUpdates() {
  const meta = useMeta()
  const enabled = meta.data?.live?.enabled === true
  const { client } = useKeel()
  const queryClient = useQueryClient()
  useEffect(() => {
    if (!enabled) return
    const controller = new AbortController()
    let pending: LiveEvent[] = []
    let timer: ReturnType<typeof setTimeout> | undefined
    let alarms = false
    const flush = () => {
      timer = undefined
      const events = pending
      pending = []
      if (alarms || events.some((e) => e.type === 'reset')) void queryClient.invalidateQueries({ queryKey: alarmKeys.all })
      alarms = false
      const plan = planInvalidation(events, queryClient.getQueryData<MetaDocument>(keelKeys.meta()), cachedVersionOf(queryClient))
      void applyInvalidation(queryClient, plan)
    }
    telemetryStreams.attach(client)
    void connectLive(client, {
      signal: controller.signal,
      onStatus: (status) => {
        setStatus(status)
        if (status === 'off') telemetryStreams.setConnection(null)
      },
      onHello: (connection) => telemetryStreams.setConnection(connection),
      onTelemetry: (event) => telemetryStreams.dispatch(event),
      onEvent: (event) => {
        if (event.type === 'reset' && event.reason === 'server') telemetryStreams.reset()
        pending.push(event)
        timer ??= setTimeout(flush, LIVE_DEBOUNCE_MS)
      },
      onAlarm: (alarm) => {
        alarms = true
        publishAlarm(alarm)
        timer ??= setTimeout(flush, LIVE_DEBOUNCE_MS)
      },
    })
    return () => {
      controller.abort()
      telemetryStreams.attach(null)
      if (timer) clearTimeout(timer)
      setStatus('off')
    }
  }, [enabled, client, queryClient])
  return null
}
