import type { CSSProperties } from 'react'
import { evaluate, type EvaluationContext } from '../api/evaluate'
import type { AppearanceRuleMeta, EntityMeta } from '../api/types'
import type { FormValues } from '../schema/formValues'

/** The merged effect of the matching Conditional Appearance rules on one target (unset props are absent). */
export interface AppearanceEffect {
  visible?: boolean
  enabled?: boolean
  backColor?: string
  fontColor?: string
  bold?: boolean
  italic?: boolean
  strike?: boolean
}

export interface AppearanceResult {
  /** Effect of rules targeting "*" (the whole row / form). */
  row: AppearanceEffect
  /** Effects per member / calculated / collection name (without the row effect). */
  items: Record<string, AppearanceEffect>
}

const EMPTY: AppearanceResult = { row: {}, items: {} }
const PROPS = ['visible', 'enabled', 'backColor', 'fontColor', 'bold', 'italic', 'strike'] as const

const merge = (into: AppearanceEffect, rule: AppearanceRuleMeta) => {
  for (const p of PROPS) if (rule[p] !== undefined) (into as Record<string, unknown>)[p] = rule[p]
}

/**
 * Evaluates the entity's appearance rules for one row / form: rules of the context (`any` or the given one) whose criteria match
 * (UNKNOWN counts as no match), applied in ascending priority then declaration order; for each prop the last matching rule wins.
 * UI only — the server never enforces visible / enabled.
 */
export function appearanceFor(entity: EntityMeta, context: 'list' | 'detail', values: FormValues, ctx: EvaluationContext = {}): AppearanceResult {
  const rules = entity.appearance
  if (!rules || rules.length === 0) return EMPTY
  const ordered = rules
    .map((rule, index) => ({ rule, index }))
    .filter(({ rule }) => rule.context === 'any' || rule.context === context)
    .sort((a, b) => a.rule.priority - b.rule.priority || a.index - b.index)
  const result: AppearanceResult = { row: {}, items: {} }
  for (const { rule } of ordered) {
    if (rule.criteria && evaluate(entity, rule.criteria, values, ctx) !== true) continue
    for (const target of rule.targets) {
      if (target === '*') merge(result.row, rule)
      else merge((result.items[target] ??= {}), rule)
    }
  }
  return result
}

/** The effect on one item: the row effect overridden by the item's own. */
export const itemEffect = (result: AppearanceResult, name: string): AppearanceEffect => ({ ...result.row, ...result.items[name] })

/**
 * "red.1" → Mantine CSS variable, "#hex" as is, "red" → the color's filled shade, "red.light" → the theme-aware light variant
 * (`--mantine-color-red-light` as background, `--mantine-color-red-light-color` as text: readable in light and dark schemes).
 */
export const appearanceColor = (color: string, as: 'back' | 'font' = 'back'): string => {
  if (color.startsWith('#')) return color
  const [name, shade] = color.split('.')
  if (shade === 'light') return as === 'back' ? `var(--mantine-color-${name}-light)` : `var(--mantine-color-${name}-light-color)`
  return shade === undefined ? `var(--mantine-color-${name}-filled)` : `var(--mantine-color-${name}-${shade})`
}

/** Inline style of an effect (background, color, weight, italic, line-through); a light background brings its text color. */
export const appearanceStyle = (effect: AppearanceEffect): CSSProperties | undefined => {
  const style: CSSProperties = {}
  if (effect.backColor) style.backgroundColor = appearanceColor(effect.backColor)
  if (effect.backColor?.endsWith('.light') && !effect.fontColor) style.color = appearanceColor(effect.backColor, 'font')
  if (effect.fontColor) style.color = appearanceColor(effect.fontColor, 'font')
  if (effect.bold) style.fontWeight = 700
  if (effect.italic) style.fontStyle = 'italic'
  if (effect.strike) style.textDecoration = 'line-through'
  return Object.keys(style).length > 0 ? style : undefined
}
