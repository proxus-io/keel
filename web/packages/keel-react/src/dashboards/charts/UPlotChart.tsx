// Imperative uPlot wrapper: loaded lazily (its own chunk), created once per series structure / theme, data pushed with setData
// (live appends never re-create the chart), resized with setSize.

import type uPlot from 'uplot'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { buildUPlotOptions, type UPlotSpec } from './uplotOptions'

type UPlotModule = typeof uPlot

let loaded: UPlotModule | null = null
let loading: Promise<UPlotModule> | null = null

/** Loads uPlot once (dynamic import: dashboards without time series never download it). */
export const loadUPlot = (): Promise<UPlotModule> =>
  (loading ??= import('uplot').then((m) => {
    loaded = m.default
    return loaded
  }))

/** Test seam: provide a module (or a fake) synchronously. */
export const setUPlotModule = (module: UPlotModule | null): void => {
  loaded = module
  loading = module ? Promise.resolve(module) : null
}

const useUPlotModule = (): UPlotModule | null => {
  const [module, setModule] = useState<UPlotModule | null>(() => loaded) // a lazy initializer: uPlot is a function, useState(loaded) would call it
  useEffect(() => {
    if (module) return
    let alive = true
    void loadUPlot().then((m) => {
      if (alive) setModule(() => m)
    })
    return () => {
      alive = false
    }
  }, [module])
  return module
}

export interface UPlotChartProps {
  spec: UPlotSpec
  /** Columns [x (epoch ms), y1, y2...]. */
  data: (number | null)[][]
  width: number
  height: number
  onZoom?: (from: number, to: number) => void
  ariaLabel: string
}

/** Structure of a spec (what requires a new chart): series styles and colors, thresholds, zone, axis bounds, theme. */
const structureKey = (spec: UPlotSpec): string =>
  JSON.stringify([
    spec.series.map((s) => [s.label, s.color, s.style, s.interpolation, s.lineWidth, s.fillOpacity, s.showPoints]),
    spec.series.map((s) => s.scale), spec.axes.map((a) => [a.scale, a.side, a.show, a.unit, a.min, a.max, a.softMin, a.softMax, a.color]),
    spec.thresholds, spec.zone, spec.stacked, spec.tooltip, spec.theme.scheme, spec.theme.text, spec.syncKey,
  ])

export function UPlotChart({ spec, data, width, height, onZoom, ariaLabel }: UPlotChartProps) {
  const U = useUPlotModule()
  const host = useRef<HTMLDivElement | null>(null)
  const chart = useRef<uPlot | null>(null)
  const latest = useRef({ spec, data, onZoom, width, height })
  useLayoutEffect(() => {
    latest.current = { spec, data, onZoom, width, height }
  })
  const key = structureKey(spec)

  useEffect(() => {
    const el = host.current
    if (!U || !el) return
    const { spec: s, data: d, width: w, height: h } = latest.current
    const zoom = onZoom ? (from: number, to: number) => latest.current.onZoom?.(from, to) : undefined
    const u = new U(buildUPlotOptions(U, s, { width: w, height: h }, zoom), d as uPlot.AlignedData, el)
    chart.current = u
    return () => {
      u.destroy()
      chart.current = null
    }
    // Re-created on structure changes only; data and size are applied below.
  }, [U, key, onZoom !== undefined])

  useEffect(() => {
    chart.current?.setData(data as uPlot.AlignedData)
  }, [data])

  useEffect(() => {
    const u = chart.current
    if (u && (u.width !== Math.round(width) || u.height !== Math.round(height))) u.setSize({ width: Math.max(10, width), height: Math.max(10, height) })
  }, [width, height])

  return <div ref={host} className="keel-dash-uplot" role="img" aria-label={ariaLabel} style={{ width, height }} data-testid="keel-dash-uplot" />
}
