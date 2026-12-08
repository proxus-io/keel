// Transformations of widget frames (doc.ts Transformation), applied in the browser after expression queries and before rendering.

import { t } from '../../i18n/i18n'
import { fieldLabel } from '../data/frames'
import type { Transformation } from '../model/doc'
import type { QueryResult } from '../model/wire'
import { groupBy, pivot, reduce } from './aggregate'
import { join } from './join'
import { calculateField, filterRows, limit, organize, sortBy } from './rows'
import { TransformFailure, isOk, type StepOutput } from './util'

export const TRANSFORMATION_KINDS: readonly Transformation['kind'][] = [
  'calculateField', 'filterRows', 'organize', 'sortBy', 'limit', 'groupBy', 'join', 'reduce', 'pivot',
]

export interface TransformIssue {
  /** Index in the widget's transformations. */
  index: number
  /** Translated, user-facing. */
  message: string
}

/** One step of the pipeline for the editor's debug view (input and output frames of each transformation, disabled ones included). */
export interface TransformStep {
  index: number
  input: QueryResult[]
  output: QueryResult[]
  skipped: boolean
  issue?: string
}

const MAX_TRANSFORMATIONS = 20

const runOne = (tr: Transformation, results: QueryResult[]): StepOutput => {
  switch (tr.kind) {
    case 'calculateField':
      return calculateField(tr, results)
    case 'filterRows':
      return filterRows(tr, results)
    case 'organize':
      return organize(tr, results)
    case 'sortBy':
      return sortBy(tr, results)
    case 'limit':
      return limit(tr, results)
    case 'groupBy':
      return groupBy(tr, results)
    case 'join':
      return join(tr, results)
    case 'reduce':
      return reduce(tr, results)
    case 'pivot':
      return pivot(tr, results)
    default:
      throw new TransformFailure(t('dashexpr.issue.unknownKind', { kind: String((tr as { kind?: unknown }).kind) }))
  }
}

/** One transformation, failures caught: a failing one leaves `results` unchanged and reports its message. */
const step = (tr: Transformation, results: QueryResult[]): StepOutput => {
  try {
    return runOne(tr, results)
  } catch (e) {
    if (e instanceof TransformFailure) return { results, issue: e.message }
    return { results, issue: t('dashexpr.issue.failed', { message: e instanceof Error ? e.message : String(e) }) }
  }
}

/** Applies the enabled transformations in order to the ok frames; error / forbidden results pass through untouched. */
export const applyTransformations = (transformations: readonly Transformation[] | undefined, results: QueryResult[]): { results: QueryResult[]; issues: TransformIssue[] } => {
  if (!transformations?.length) return { results, issues: [] }
  const issues: TransformIssue[] = []
  let current = results
  transformations.slice(0, MAX_TRANSFORMATIONS).forEach((tr, index) => {
    if (tr.disabled) return
    const out = step(tr, current)
    current = out.results
    if (out.issue) issues.push({ index, message: out.issue })
  })
  return { results: current, issues }
}

export const transformSteps = (transformations: readonly Transformation[] | undefined, results: QueryResult[]): TransformStep[] => {
  const steps: TransformStep[] = []
  let current = results
  ;(transformations ?? []).slice(0, MAX_TRANSFORMATIONS).forEach((tr, index) => {
    if (tr.disabled) {
      steps.push({ index, input: current, output: current, skipped: true })
      return
    }
    const out = step(tr, current)
    steps.push({ index, input: current, output: out.results, skipped: false, ...(out.issue ? { issue: out.issue } : {}) })
    current = out.results
  })
  return steps
}

/** Field names and labels of the ok frames (field pickers of the transformation editors). */
export const fieldChoices = (results: readonly QueryResult[]): { value: string; label: string; type: string }[] => {
  const seen = new Set<string>()
  const out: { value: string; label: string; type: string }[] = []
  for (const r of results) {
    if (!isOk(r)) continue
    for (const f of r.frame.fields) {
      if (seen.has(f.name)) continue
      seen.add(f.name)
      out.push({ value: f.name, label: fieldLabel(f), type: f.type })
    }
  }
  return out
}
