// Imperative ECharts wrapper: the tree-shaken build loads on first use (separate chunk), one instance per element, options
// replaced on change (no echarts-for-react identity churn), resized with the widget, disposed on unmount.

import type { ECElementEvent, EChartsCoreOption, EChartsType } from 'echarts/core'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'

type InitFn = (typeof import('./echartsSetup'))['init']

let initFn: InitFn | null = null
let loading: Promise<InitFn> | null = null

/** Loads the dashboard ECharts build once. */
export const loadECharts = (): Promise<InitFn> =>
  (loading ??= import('./echartsSetup').then((m) => {
    initFn = m.init
    return initFn
  }))

/** Test seam. */
export const setEChartsInit = (fn: InitFn | null): void => {
  initFn = fn
  loading = fn ? Promise.resolve(fn) : null
}

const useInit = (): InitFn | null => {
  const [fn, setFn] = useState<InitFn | null>(() => initFn)
  useEffect(() => {
    if (fn) return
    let alive = true
    void loadECharts().then((f) => {
      if (alive) setFn(() => f)
    })
    return () => {
      alive = false
    }
  }, [fn])
  return fn
}

export interface EChartProps {
  option: EChartsCoreOption
  width: number
  height: number
  ariaLabel: string
  onClick?: (event: ECElementEvent) => void
}

export function EChart({ option, width, height, ariaLabel, onClick }: EChartProps) {
  const init = useInit()
  const host = useRef<HTMLDivElement | null>(null)
  const chart = useRef<EChartsType | null>(null)
  const click = useRef(onClick)
  useLayoutEffect(() => {
    click.current = onClick
  })

  useEffect(() => {
    const el = host.current
    if (!init || !el) return
    const c = init(el, undefined, { renderer: 'canvas', width: Math.max(10, width), height: Math.max(10, height) })
    c.on('click', (e) => click.current?.(e as ECElementEvent))
    // Whether anything was drawn (e2e guard: a production build whose chart registrations were tree-shaken draws nothing).
    c.on('finished', () => el.setAttribute('data-rendered', String(c.getZr().storage.getDisplayList(true).length > 0)))
    chart.current = c
    return () => {
      c.dispose()
      chart.current = null
    }
    // Created once per loaded module; size and option are applied below.
  }, [init])

  useEffect(() => {
    chart.current?.setOption(option, { notMerge: true, lazyUpdate: true })
  }, [option, init])

  useEffect(() => {
    chart.current?.resize({ width: Math.max(10, width), height: Math.max(10, height) })
  }, [width, height])

  return <div ref={host} className="keel-dash-echart" role="img" aria-label={ariaLabel} style={{ width, height }} data-testid="keel-dash-echart" />
}
