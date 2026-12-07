// Y axes of a time series: one per unit (auto) or one shared (single). The first axis sits left and draws the grid; the others sit
// right. A field's `axisPlacement` overrides the side (or hides the axis); `min` / `max` are hard bounds of its axis, `axisSoftMin`
// / `axisSoftMax` soft ones (the axis shows at least that far and extends with the data).

export type AxisMode = 'auto' | 'single'
export type AxisPlacement = 'left' | 'right' | 'hidden'

export interface AxisSeriesInput {
  unit?: string
  placement?: AxisPlacement
  min?: number
  max?: number
  softMin?: number
  softMax?: number
  /** Resolved series color (labels of an axis that carries one series take it). */
  color: string
}

export interface AxisSpec {
  /** uPlot scale key: the first axis is `y`, then `y2`, `y3`... */
  scale: string
  side: 'left' | 'right'
  show: boolean
  unit?: string
  min?: number
  max?: number
  softMin?: number
  softMax?: number
  /** Tick label color of an axis that carries exactly one series (null = neutral). */
  color: string | null
}

export interface AxisLayout {
  axes: AxisSpec[]
  /** Scale key of each input series, in order. */
  scaleOf: string[]
}

const first = <T>(values: (T | undefined)[]): T | undefined => values.find((v) => v !== undefined)

/** Groups series onto y axes. */
export const layoutAxes = (series: readonly AxisSeriesInput[], mode: AxisMode): AxisLayout => {
  const groups: { key: string; members: number[] }[] = []
  const scaleOf: string[] = []
  series.forEach((s, i) => {
    const key = mode === 'single' ? (s.placement ? `p:${s.placement}|${s.unit ?? ''}` : 'main') : `${s.unit ?? ''}|${s.placement ?? ''}`
    let group = groups.find((g) => g.key === key)
    if (!group) {
      group = { key, members: [] }
      groups.push(group)
    }
    group.members.push(i)
  })
  const axes = groups.map((g, gi): AxisSpec => {
    const members = g.members.map((i) => series[i]!)
    const placement = first(members.map((m) => m.placement))
    const scale = gi === 0 ? 'y' : `y${gi + 1}`
    for (const i of g.members) scaleOf[i] = scale
    return {
      scale,
      side: placement === 'left' || placement === 'right' ? placement : gi === 0 ? 'left' : 'right',
      show: placement !== 'hidden',
      unit: first(members.map((m) => m.unit)),
      min: first(members.map((m) => m.min)),
      max: first(members.map((m) => m.max)),
      softMin: first(members.map((m) => m.softMin)),
      softMax: first(members.map((m) => m.softMax)),
      color: groups.length > 1 && members.length === 1 ? members[0]!.color : null,
    }
  })
  return { axes, scaleOf }
}

/** The range of an axis for the data range `min`..`max`: hard bounds win, soft bounds widen, 6% headroom, 0 kept when near. */
export const axisRange = (axis: Pick<AxisSpec, 'min' | 'max' | 'softMin' | 'softMax'>, min: number | null, max: number | null): [number, number] => {
  let lo = min ?? axis.softMin ?? axis.min ?? 0
  let hi = max ?? axis.softMax ?? axis.max ?? 1
  if (axis.softMin !== undefined) lo = Math.min(lo, axis.softMin)
  if (axis.softMax !== undefined) hi = Math.max(hi, axis.softMax)
  if (lo === hi) {
    lo -= 1
    hi += 1
  }
  const pad = (hi - lo) * 0.06
  const low = axis.min ?? (axis.softMin !== undefined && axis.softMin <= lo ? lo : lo >= 0 && lo - pad < 0 ? 0 : lo - pad)
  const high = axis.max ?? (axis.softMax !== undefined && axis.softMax >= hi ? hi : hi + pad)
  return low < high ? [low, high] : [low, low + 1]
}
