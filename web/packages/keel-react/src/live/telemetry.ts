// STUB (owned by the live telemetry track): interest-based telemetry streaming over the shared /api/events SSE connection.
// subscribeTelemetry registers one subscription (PUT /api/live/subscriptions with the connection's full set) and calls the
// handler with coalesced frames; the returned function unsubscribes. Data stays out of React state (append to ring buffers).

import type { LiveSubscription } from '../dashboards/model/wire'

export interface TelemetryFrame {
  type: 'telemetry'
  key: string
  seq: number
  /** Epoch ms. */
  t: number[]
  /** Per field; window mode adds `${field}.min` / `${field}.max`. With splitBy, fields are `${field}|${seriesKey}`. */
  values: Record<string, (number | null)[]>
}

export interface TelemetryGap {
  type: 'gap'
  key: string
  /** Epoch ms from which the client should backfill from history. */
  from: number
}

export type TelemetryEvent = TelemetryFrame | TelemetryGap

export function subscribeTelemetry(_subscription: LiveSubscription, _handler: (event: TelemetryEvent) => void): () => void {
  return () => {}
}
