// Transformations of widget frames (doc.ts Transformation), applied in the browser after expression queries and before rendering.
// CONTRACT (stub: the engine implements these exports with exactly these signatures).

import type { Transformation } from '../model/doc'
import type { QueryResult } from '../model/wire'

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

/** Applies the enabled transformations in order to the ok frames; error / forbidden results pass through untouched. */
export const applyTransformations = (_transformations: readonly Transformation[] | undefined, _results: QueryResult[]): { results: QueryResult[]; issues: TransformIssue[] } => {
  throw new Error('not implemented')
}

export const transformSteps = (_transformations: readonly Transformation[] | undefined, _results: QueryResult[]): TransformStep[] => {
  throw new Error('not implemented')
}

/** Field names and labels of the ok frames (field pickers of the transformation editors). */
export const fieldChoices = (_results: readonly QueryResult[]): { value: string; label: string; type: string }[] => {
  throw new Error('not implemented')
}
