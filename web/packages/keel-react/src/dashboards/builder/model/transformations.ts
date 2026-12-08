// Editing a widget's transformations (pure): list operations, a sensible default per kind from the input fields, one-line summaries,
// and index bookkeeping for the editor's open / debug cards when cards move.

import { t } from '../../../i18n/i18n'
import type { DashboardWidget, TransformAggregate, Transformation } from '../../model/doc'

export type TransformKind = Transformation['kind']

/** The document allows at most 20 transformations per widget. */
export const MAX_TRANSFORMATIONS = 20
export const TRANSFORM_AGGREGATES: TransformAggregate[] = ['sum', 'avg', 'min', 'max', 'count', 'first', 'last']
export const REDUCE_CALCS = ['last', 'lastNotNull', 'first', 'min', 'max', 'mean', 'sum', 'count', 'delta', 'range'] as const
export const LIMIT_MAX = 10000

/** Kinds working on one query's frame when `ref` is set (join and reduce always merge every frame). */
export const hasRef = (kind: TransformKind): boolean => kind !== 'join' && kind !== 'reduce'

export interface FieldChoice {
  value: string
  label: string
  type: string
}

const ofType = (fields: readonly FieldChoice[], ...types: string[]) => fields.filter((f) => types.includes(f.type))

/** A unique field name: base, base 2, base 3... */
export const uniqueName = (base: string, taken: readonly string[]): string => {
  if (!taken.includes(base)) return base
  for (let n = 2; ; n++) if (!taken.includes(`${base} ${n}`)) return `${base} ${n}`
}

/** A new transformation of `kind`, preset from the input fields where a sensible choice exists. */
export const defaultTransformation = (kind: TransformKind, fields: readonly FieldChoice[] = []): Transformation => {
  const numbers = ofType(fields, 'number')
  const labels = ofType(fields, 'string', 'id', 'boolean')
  switch (kind) {
    case 'calculateField':
      return { kind, expression: '', alias: uniqueName('Result', fields.map((f) => f.value)) }
    case 'filterRows':
      return { kind, expression: '' }
    case 'organize':
      return { kind }
    case 'sortBy':
      return { kind, field: (numbers[0] ?? fields[0])?.value ?? '', desc: true }
    case 'limit':
      return { kind, count: 10 }
    case 'groupBy':
      return { kind, by: labels[0] ? [labels[0].value] : [], aggregates: numbers[0] ? [{ field: numbers[0].value, fn: 'sum' }] : [] }
    case 'join':
      return { kind, mode: 'outer' }
    case 'reduce':
      return { kind, calcs: ['last', 'min', 'max', 'mean'] }
    case 'pivot':
      return { kind, row: labels[0]?.value ?? '', column: labels[1]?.value ?? '', value: numbers[0]?.value ?? '', fn: 'sum' }
  }
}

export const addTransformation = (list: readonly Transformation[], tr: Transformation): Transformation[] =>
  list.length >= MAX_TRANSFORMATIONS ? [...list] : [...list, tr]

export const updateTransformation = (list: readonly Transformation[], index: number, tr: Transformation): Transformation[] =>
  list.map((x, i) => (i === index ? tr : x))

export const removeTransformation = (list: readonly Transformation[], index: number): Transformation[] => list.filter((_, i) => i !== index)

/** Moves the item at `from` to `to` (clamped); out-of-range `from` leaves the list as it is. */
export const moveTransformation = (list: readonly Transformation[], from: number, to: number): Transformation[] => {
  const next = [...list]
  if (from < 0 || from >= next.length) return next
  const target = Math.max(0, Math.min(next.length - 1, to))
  const [item] = next.splice(from, 1)
  next.splice(target, 0, item!)
  return next
}

/** A copy of the item right after it (unless the list is full). */
export const duplicateTransformation = (list: readonly Transformation[], index: number): Transformation[] => {
  const item = list[index]
  if (!item || list.length >= MAX_TRANSFORMATIONS) return [...list]
  return [...list.slice(0, index + 1), structuredClone(item), ...list.slice(index + 1)]
}

/** Enables a disabled item, disables an enabled one (`disabled` is omitted when enabled). */
export const toggleTransformation = (list: readonly Transformation[], index: number): Transformation[] =>
  list.map((x, i) => {
    if (i !== index) return x
    if (x.disabled) {
      const { disabled: _, ...rest } = x
      return rest as Transformation
    }
    return { ...x, disabled: true }
  })

/** The widget with `list` as its transformations (omitted when empty). */
export const withTransformations = (widget: DashboardWidget, list: readonly Transformation[]): DashboardWidget => {
  const { transformations: _, ...rest } = widget
  return list.length ? { ...rest, transformations: [...list] } : rest
}

// ---- index bookkeeping of open / debug cards ---------------------------------------------------------------------------------

export const indexesAfterMove = (indexes: readonly number[], from: number, to: number): number[] =>
  indexes.map((i) => {
    if (i === from) return to
    if (from < to && i > from && i <= to) return i - 1
    if (from > to && i >= to && i < from) return i + 1
    return i
  })

export const indexesAfterRemove = (indexes: readonly number[], removed: number): number[] =>
  indexes.filter((i) => i !== removed).map((i) => (i > removed ? i - 1 : i))

/** After inserting at `at` (the inserted index itself is not included). */
export const indexesAfterInsert = (indexes: readonly number[], at: number): number[] => indexes.map((i) => (i >= at ? i + 1 : i))

export const toggleIndex = (indexes: readonly number[], index: number): number[] =>
  indexes.includes(index) ? indexes.filter((i) => i !== index) : [...indexes, index]

// ---- summaries -----------------------------------------------------------------------------------------------------------------

export const aggregateLabel = (fn: TransformAggregate): string => t(`dashbuild.fn.${fn}`)
export const calcLabel = (calc: string): string => t(`dashexpr.calc.${calc}`)

const oneLine = (text: string, max = 60) => {
  const flat = text.replace(/\s+/g, ' ').trim()
  return flat.length > max ? `${flat.slice(0, max - 1)}…` : flat
}

const body = (tr: Transformation): string | null => {
  switch (tr.kind) {
    case 'calculateField':
      return tr.expression.trim() && tr.alias ? t('dashbuild.transform.summary.calculateField', { alias: tr.alias, expression: oneLine(tr.expression) }) : null
    case 'filterRows':
      return tr.expression.trim() ? t('dashbuild.transform.summary.filterRows', { expression: oneLine(tr.expression) }) : null
    case 'organize': {
      const parts = [
        tr.exclude?.length ? t('dashbuild.transform.summary.hidden', { count: tr.exclude.length }) : '',
        Object.keys(tr.rename ?? {}).length ? t('dashbuild.transform.summary.renamed', { count: Object.keys(tr.rename ?? {}).length }) : '',
        tr.order?.length ? t('dashbuild.transform.summary.ordered') : '',
      ].filter(Boolean)
      return parts.length ? parts.join(', ') : null
    }
    case 'sortBy':
      return tr.field ? t(tr.desc ? 'dashbuild.transform.summary.sortDesc' : 'dashbuild.transform.summary.sortAsc', { field: tr.field }) : null
    case 'limit':
      return t('dashbuild.transform.summary.limit', { count: tr.count })
    case 'groupBy':
      return tr.by.length
        ? t('dashbuild.transform.summary.groupBy', { by: tr.by.join(', '), aggregates: tr.aggregates.map((a) => `${aggregateLabel(a.fn)}(${a.field})`).join(', ') || '–' })
        : null
    case 'join':
      return t(tr.mode === 'inner' ? 'dashbuild.transform.summary.joinInner' : 'dashbuild.transform.summary.joinOuter', { field: tr.on || t('dashbuild.transform.timeField') })
    case 'reduce':
      return tr.calcs.length ? tr.calcs.map(calcLabel).join(', ') : null
    case 'pivot':
      return tr.row && tr.column && tr.value
        ? t('dashbuild.transform.summary.pivot', { row: tr.row, column: tr.column, value: `${aggregateLabel(tr.fn ?? 'sum')}(${tr.value})` })
        : null
  }
}

/** One line describing the settings ("Total = Price * Quantity · only A"); "not set up yet" when required settings are missing. */
export const transformationSummary = (tr: Transformation): string => {
  const text = body(tr) ?? t('dashbuild.transform.summary.incomplete')
  const ref = 'ref' in tr && tr.ref ? tr.ref : undefined
  return ref ? `${text} · ${t('dashbuild.transform.summary.only', { ref })}` : text
}
