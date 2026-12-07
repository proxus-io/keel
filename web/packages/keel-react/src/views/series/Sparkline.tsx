import { sparkPath } from './seriesModel'

export interface SparklineProps {
  values: readonly (number | null)[]
  step?: boolean
  width?: number
  height?: number
  label: string
}

/** A tiny inline SVG line of bucketed values (gaps stay open); decorative next to the value, so it carries a text label only. */
export function Sparkline({ values, step = false, width = 120, height = 28, label }: SparklineProps) {
  const d = sparkPath(values, width, height, step)
  return (
    <svg width={width} height={height} viewBox={`0 0 ${width} ${height}`} role="img" aria-label={label} data-testid="keel-series-sparkline">
      {d ? <path d={d} fill="none" stroke="var(--mantine-primary-color-filled)" strokeWidth={1.5} strokeLinejoin="round" /> : null}
    </svg>
  )
}
