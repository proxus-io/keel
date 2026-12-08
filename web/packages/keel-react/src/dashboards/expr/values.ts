// Value semantics shared by row and query evaluation: operators, element-wise functions, reducers and series functions.

import type { ExprNode } from './index'

export type Value = number | string | boolean | null

type BinaryOp = Extract<ExprNode, { kind: 'binary' }>['op']

export const truthy = (v: Value): boolean => (v === null ? false : typeof v === 'boolean' ? v : typeof v === 'number' ? v !== 0 && !Number.isNaN(v) : v.length > 0)

/** Number of a value for arithmetic (booleans 1 / 0); null for null, strings and non-finite numbers. */
export const num = (v: Value | undefined): number | null =>
  typeof v === 'number' ? (Number.isFinite(v) ? v : null) : typeof v === 'boolean' ? (v ? 1 : 0) : null

const finite = (n: number): number | null => (Number.isFinite(n) ? n : null)

const text = (v: Value): string => (typeof v === 'string' ? v : String(v))

const compare = (a: Value, b: Value): number | null => {
  if (typeof a === 'string' && typeof b === 'string') return a < b ? -1 : a > b ? 1 : 0
  const x = num(a)
  const y = num(b)
  return x === null || y === null ? null : x - y
}

const equals = (a: Value, b: Value): boolean => {
  if (a === null || b === null) return a === b
  if (typeof a === 'string' || typeof b === 'string') return a === b
  return num(a) === num(b)
}

export const binary = (op: BinaryOp, a: Value, b: Value): Value => {
  switch (op) {
    case 'and':
      return truthy(a) && truthy(b)
    case 'or':
      return truthy(a) || truthy(b)
    case '==':
      return equals(a, b)
    case '!=':
      return !equals(a, b)
    default:
      break
  }
  if (a === null || b === null) return null
  if (op === '<' || op === '<=' || op === '>' || op === '>=') {
    const c = compare(a, b)
    if (c === null) return null
    return op === '<' ? c < 0 : op === '<=' ? c <= 0 : op === '>' ? c > 0 : c >= 0
  }
  if (op === '+' && (typeof a === 'string' || typeof b === 'string')) return text(a) + text(b)
  const x = num(a)
  const y = num(b)
  if (x === null || y === null) return null
  switch (op) {
    case '+':
      return finite(x + y)
    case '-':
      return finite(x - y)
    case '*':
      return finite(x * y)
    case '/':
      return y === 0 ? null : finite(x / y)
    case '%':
      return y === 0 ? null : finite(x % y)
    case '^':
      return finite(Math.pow(x, y))
  }
}

export const unary = (op: '-' | 'not', a: Value): Value => {
  if (op === 'not') return !truthy(a)
  const x = num(a)
  return x === null ? null : x === 0 ? 0 : -x
}

/** Rounds half away from zero to `digits` decimals (round(-1.25, 1) = -1.3), robust to binary representation (1.005 → 1.01). */
export const roundHalfAway = (x: number, digits: number): number => {
  const d = Math.max(-15, Math.min(15, Math.trunc(digits)))
  const shifted = Number(`${Math.abs(x)}e${d}`)
  const r = Number.isFinite(shifted) ? Number(`${Math.round(shifted)}e${-d}`) : Math.abs(x)
  return x < 0 ? -r : r
}

const unaryMath = (f: (x: number) => number) => (args: Value[]): Value => {
  const x = num(args[0])
  return x === null ? null : finite(f(x))
}

/** Element-wise functions (one value per point; args are the aligned argument values). */
export const ELEMENTWISE: Readonly<Record<string, (args: Value[]) => Value>> = {
  abs: unaryMath(Math.abs),
  floor: unaryMath(Math.floor),
  ceil: unaryMath(Math.ceil),
  sqrt: unaryMath((x) => (x < 0 ? NaN : Math.sqrt(x))),
  log: unaryMath((x) => (x <= 0 ? NaN : Math.log(x))),
  log10: unaryMath((x) => (x <= 0 ? NaN : Math.log10(x))),
  exp: unaryMath(Math.exp),
  round: (args) => {
    const x = num(args[0])
    if (x === null) return null
    const d = args.length > 1 ? num(args[1]) : 0
    return d === null ? null : finite(roundHalfAway(x, d))
  },
  pow: (args) => binary('^', args[0] ?? null, args[1] ?? null),
  clamp: (args) => {
    const x = num(args[0])
    const lo = num(args[1])
    const hi = num(args[2])
    if (x === null) return null
    return Math.min(hi ?? Infinity, Math.max(lo ?? -Infinity, x))
  },
  if: (args) => (truthy(args[0] ?? null) ? (args[1] ?? null) : (args[2] ?? null)),
  coalesce: (args) => {
    for (const a of args) if (a !== null && a !== undefined) return a
    return null
  },
  isnull: (args) => args[0] === null || args[0] === undefined,
  min: (args) => extreme(args, (a, b) => a < b),
  max: (args) => extreme(args, (a, b) => a > b),
}

const extreme = (args: Value[], better: (a: number, b: number) => boolean): Value => {
  let best: number | null = null
  for (const a of args) {
    const x = num(a)
    if (x !== null && (best === null || better(x, best))) best = x
  }
  return best
}

/** Reducers over a column / series (nulls ignored; count = non-null values). */
export const reduceColumn = (name: string, values: readonly Value[]): Value => {
  if (name === 'first' || name === 'last') {
    if (name === 'first') {
      for (const v of values) if (v !== null && v !== undefined) return v
    } else {
      for (let i = values.length - 1; i >= 0; i--) if (values[i] !== null && values[i] !== undefined) return values[i]!
    }
    return null
  }
  if (name === 'count') {
    let c = 0
    for (const v of values) if (v !== null && v !== undefined) c++
    return c
  }
  const nums: number[] = []
  for (const v of values) {
    const x = num(v)
    if (x !== null) nums.push(x)
  }
  if (nums.length === 0) return null
  switch (name) {
    case 'sum':
      return finite(nums.reduce((a, b) => a + b, 0))
    case 'avg':
      return finite(nums.reduce((a, b) => a + b, 0) / nums.length)
    case 'min':
      return nums.reduce((a, b) => (b < a ? b : a))
    case 'max':
      return nums.reduce((a, b) => (b > a ? b : a))
    case 'median': {
      nums.sort((a, b) => a - b)
      const mid = nums.length >> 1
      return nums.length % 2 ? nums[mid]! : (nums[mid - 1]! + nums[mid]!) / 2
    }
    default:
      return null
  }
}

/** Series functions over row order. `times` (epoch ms) feeds rate; without it rate is null everywhere. `n` is movingavg's window. */
export const seriesColumn = (name: string, values: readonly Value[], times: readonly (number | string | null)[] | null, n: number | null): Value[] => {
  const len = values.length
  const out: Value[] = new Array<Value>(len)
  switch (name) {
    case 'delta':
    case 'rate':
      for (let i = 0; i < len; i++) {
        const cur = num(values[i])
        const prev = i > 0 ? num(values[i - 1]) : null
        if (cur === null || prev === null) {
          out[i] = null
          continue
        }
        if (name === 'delta') {
          out[i] = cur - prev
          continue
        }
        const t1 = times ? times[i] : null
        const t0 = times ? times[i - 1] : null
        const dt = typeof t1 === 'number' && typeof t0 === 'number' ? (t1 - t0) / 1000 : 0
        out[i] = dt > 0 ? (cur - prev) / dt : null
      }
      return out
    case 'cumsum': {
      let s = 0
      for (let i = 0; i < len; i++) {
        s += num(values[i]) ?? 0
        out[i] = s
      }
      return out
    }
    case 'movingavg': {
      const w = n === null ? 0 : Math.trunc(n)
      if (w < 1) return out.fill(null)
      // The last ≤ w non-null points (window of non-null values); a null point stays null.
      const seen: number[] = []
      let start = 0
      let sum = 0
      for (let i = 0; i < len; i++) {
        const x = num(values[i])
        if (x === null) {
          out[i] = null
          continue
        }
        seen.push(x)
        sum += x
        if (seen.length - start > w) sum -= seen[start++]!
        out[i] = sum / (seen.length - start)
      }
      return out
    }
    default:
      return out.fill(null)
  }
}
