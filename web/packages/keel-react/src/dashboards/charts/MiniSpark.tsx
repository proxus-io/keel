// A tiny canvas sparkline (stat tiles, table cells): one path, gradient area, no axes. Canvas, not SVG: hundreds of live tiles
// redraw without DOM churn.

import { useEffect, useRef } from 'react'
import { resolveCssColor, useSchemeKey, withAlpha } from './chartTheme'

export interface MiniSparkProps {
  values: readonly (number | null)[]
  /** CSS color (theme variables allowed). */
  color: string
  width: number
  height: number
  /** Fill under the line (default true). */
  area?: boolean
  label: string
}

/** Points of a sparkline in a box (nulls break the line); exported for tests. */
export const sparkPoints = (values: readonly (number | null)[], width: number, height: number, pad = 2): ({ x: number; y: number } | null)[] => {
  const nums = values.filter((v): v is number => v !== null && Number.isFinite(v))
  if (nums.length === 0) return []
  const min = Math.min(...nums)
  const max = Math.max(...nums)
  const span = max - min || 1
  const step = values.length > 1 ? (width - pad * 2) / (values.length - 1) : 0
  return values.map((v, i) => (v === null || !Number.isFinite(v) ? null : {
    x: pad + i * step,
    y: max === min ? height / 2 : pad + (height - pad * 2) * (1 - (v - min) / span),
  }))
}

export function MiniSpark({ values, color, width, height, area = true, label }: MiniSparkProps) {
  const canvas = useRef<HTMLCanvasElement | null>(null)
  const scheme = useSchemeKey()
  useEffect(() => {
    const el = canvas.current
    const ctx = el?.getContext?.('2d')
    if (!el || !ctx) return
    const ratio = typeof devicePixelRatio === 'number' ? Math.min(2, devicePixelRatio) : 1
    el.width = Math.round(width * ratio)
    el.height = Math.round(height * ratio)
    ctx.setTransform(ratio, 0, 0, ratio, 0, 0)
    ctx.clearRect(0, 0, width, height)
    const stroke = resolveCssColor(color, scheme)
    const pts = sparkPoints(values, width, height)
    ctx.lineWidth = 1.5
    ctx.lineJoin = 'round'
    ctx.strokeStyle = stroke
    let run: { x: number; y: number }[] = []
    const flush = () => {
      if (run.length === 0) return
      if (area && run.length > 1) {
        const g = ctx.createLinearGradient(0, 0, 0, height)
        g.addColorStop(0, withAlpha(stroke, 0.22))
        g.addColorStop(1, withAlpha(stroke, 0.02))
        ctx.fillStyle = g
        ctx.beginPath()
        ctx.moveTo(run[0]!.x, height)
        for (const p of run) ctx.lineTo(p.x, p.y)
        ctx.lineTo(run[run.length - 1]!.x, height)
        ctx.closePath()
        ctx.fill()
      }
      ctx.beginPath()
      run.forEach((p, i) => (i === 0 ? ctx.moveTo(p.x, p.y) : ctx.lineTo(p.x, p.y)))
      ctx.stroke()
      run = []
    }
    for (const p of pts) {
      if (p) run.push(p)
      else flush()
    }
    flush()
  }, [values, color, width, height, area, scheme])
  return <canvas ref={canvas} style={{ width, height, display: 'block' }} role="img" aria-label={label} data-testid="keel-dash-spark" />
}
