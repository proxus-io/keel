// Live points of one widget query, kept outside React state: a bounded column store appended by telemetry frames and merged
// behind the query's history frame when rendering.

import type { DataFrame, FrameField } from '../model/wire'

/** Default point capacity per query (oldest points are dropped first). */
export const LIVE_CAPACITY = 5000

/** Columnar ring of live points: times plus one column per field key (`field`, `field.min`, `field.max`, `field|series`). */
export class LiveBuffer {
  readonly capacity: number
  private times: number[] = []
  private cols = new Map<string, (number | null)[]>()
  /** Highest sequence number applied (frames at or below it are duplicates after a reconnect). */
  seq = -1

  constructor(capacity = LIVE_CAPACITY) {
    this.capacity = Math.max(1, capacity)
  }

  get length(): number {
    return this.times.length
  }

  /** Appends a coalesced frame (points not newer than the last one are dropped: frames may overlap after a gap / replay). */
  append(t: readonly number[], values: Readonly<Record<string, readonly (number | null)[]>>, seq?: number): number {
    if (seq !== undefined) {
      if (seq <= this.seq) return 0
      this.seq = seq
    }
    let added = 0
    const last = this.times.length > 0 ? this.times[this.times.length - 1]! : -Infinity
    for (let i = 0; i < t.length; i++) {
      const at = t[i]!
      if (!(at > last) && added === 0) continue
      const n = this.times.length
      this.times.push(at)
      for (const [key, col] of Object.entries(values)) {
        let target = this.cols.get(key)
        if (!target) {
          target = new Array<number | null>(n).fill(null)
          this.cols.set(key, target)
        }
        target.push(col[i] ?? null)
      }
      for (const [key, target] of this.cols) if (!(key in values)) target.push(null)
      added++
    }
    // Amortised trim: drop the oldest quarter once over capacity.
    if (this.times.length > this.capacity * 1.25) this.dropFirst(this.times.length - this.capacity)
    return added
  }

  /** Drops points older than `t` (sliding window). */
  trimBefore(t: number): void {
    let n = 0
    while (n < this.times.length && this.times[n]! < t) n++
    if (n > 0) this.dropFirst(n)
  }

  clear(): void {
    this.times = []
    this.cols.clear()
  }

  private dropFirst(n: number): void {
    this.times = this.times.slice(n)
    for (const [key, col] of this.cols) this.cols.set(key, col.slice(n))
  }

  /** Points newer than `after` (epoch ms): times and the columns by key. */
  since(after: number): { t: number[]; values: Map<string, (number | null)[]> } {
    let start = this.times.length
    while (start > 0 && this.times[start - 1]! > after) start--
    const values = new Map<string, (number | null)[]>()
    for (const [key, col] of this.cols) values.set(key, col.slice(start))
    return { t: this.times.slice(start), values }
  }
}

/** The live column of a history field: exact name, `member|series` (split-by), or the member itself. A `Max(…)` / `Min(…)` series
 * takes the window's `.max` / `.min` column first, so a spike between two ticks is not lost to the tick's last value. */
export const liveKeyOf = (field: FrameField, keys: Iterable<string>): string | undefined => {
  const extreme = /^(max|min)\(/i.exec(field.name)?.[1]?.toLowerCase()
  const base = [field.name, field.series ? `${field.member ?? field.name}|${field.series}` : null, field.member].filter(
    (k): k is string => !!k,
  )
  const candidates = extreme ? [...base.slice(1).map((k) => `${k}.${extreme}`), ...base] : base
  const set = new Set(keys)
  return candidates.find((k) => set.has(k))
}

/**
 * A history frame with the buffer's newer points appended (time field + matched columns; unmatched fields get nulls), trimmed to
 * `windowMs` behind the newest point when given (a sliding relative range).
 */
export const mergeLive = (frame: DataFrame, buffer: LiveBuffer | undefined, windowMs?: number): DataFrame => {
  const timeIndex = frame.fields.findIndex((f) => f.type === 'time')
  if (!buffer || buffer.length === 0 || timeIndex < 0) return frame
  const time = frame.fields[timeIndex]!
  const lastValue = time.values[time.values.length - 1]
  const last = typeof lastValue === 'number' ? lastValue : -Infinity
  const tail = buffer.since(last)
  if (tail.t.length === 0) return frame
  const keys = [...tail.values.keys()]
  const fields = frame.fields.map((f, i) => {
    if (i === timeIndex) return { ...f, values: [...f.values, ...tail.t] }
    const key = liveKeyOf(f, keys)
    const col = key ? tail.values.get(key) : undefined
    return { ...f, values: [...f.values, ...(col ?? new Array<null>(tail.t.length).fill(null))] }
  })
  if (windowMs === undefined) return { ...frame, fields }
  const times = fields[timeIndex]!.values as number[]
  const newest = times[times.length - 1] ?? 0
  let cut = 0
  while (cut < times.length && times[cut]! < newest - windowMs) cut++
  return cut === 0 ? { ...frame, fields } : { ...frame, fields: fields.map((f) => ({ ...f, values: f.values.slice(cut) })) }
}
