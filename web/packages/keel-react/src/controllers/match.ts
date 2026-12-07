import type { AppearanceEffect } from '../views/appearance'
import type { ActionState, ControllerDefinition, ControllerTarget, ControllerViewInfo, MemberState } from './types'

/** A registered controller: its target and position (registration index) for a deterministic order. */
export interface ControllerEntry {
  target: ControllerTarget
  definition: ControllerDefinition
  index: number
}

/** Whether a target matches a view: entity (id or name), kind, full view id and `when` must all hold. */
export const matchesTarget = (target: ControllerTarget, view: Omit<ControllerViewInfo, 'instanceId'>): boolean => {
  if (target.entity !== undefined) {
    const entities: readonly string[] = typeof target.entity === 'string' ? [target.entity] : target.entity
    if (!entities.some((e) => e === view.entity.id || e === view.entity.name)) return false
  }
  if (target.view && target.view !== 'any' && target.view !== view.kind) return false
  if (target.viewId !== undefined && target.viewId !== view.id) return false
  if (target.when && !target.when({ instanceId: '', ...view })) return false
  return true
}

/** The controllers of a view: matching entries ordered by `order`, then registration order. */
export const controllersFor = (entries: readonly ControllerEntry[], view: Omit<ControllerViewInfo, 'instanceId'>): ControllerDefinition[] =>
  entries
    .filter((e) => matchesTarget(e.target, view))
    .sort((a, b) => (a.target.order ?? 0) - (b.target.order ?? 0) || a.index - b.index)
    .map((e) => e.definition)

/**
 * Merges the member states of several controllers (in order): restrictions combine with OR (`hidden`, `readOnly`, `required`; a
 * `false` never lifts another controller's `true`), the last caption wins. Undefined when nothing is set.
 */
export const mergeMemberStates = (states: readonly MemberState[]): MemberState | undefined => {
  if (states.length === 0) return undefined
  const merged: MemberState = {}
  for (const s of states) {
    if (s.hidden) merged.hidden = true
    if (s.readOnly) merged.readOnly = true
    if (s.required) merged.required = true
    if (s.caption) merged.caption = s.caption
  }
  return Object.keys(merged).length > 0 ? merged : undefined
}

/** Merges action states (in order): hidden / disabled combine with OR; the reason is the first disabling controller's. */
export const mergeActionStates = (states: readonly ActionState[]): ActionState | undefined => {
  const merged: ActionState = {}
  for (const s of states) {
    if (s.hidden) merged.hidden = true
    if (s.disabled) {
      merged.disabled = true
      if (s.reason && !merged.reason) merged.reason = s.reason
    }
  }
  return merged.hidden || merged.disabled ? merged : undefined
}

/**
 * Applies a controller state on top of a Conditional Appearance effect: a controller may only restrict. Hidden (controller or
 * appearance) hides, read-only (controller or appearance `enabled: false`) disables; a controller cannot show what appearance hides
 * or enable what it disables. The server's trimming happens before this (unreadable members are not in the form; members the
 * caller cannot write are read-only whatever the effect says).
 */
export const restrictEffect = (effect: AppearanceEffect, state: MemberState | undefined): AppearanceEffect => {
  if (!state || (!state.hidden && !state.readOnly)) return effect
  return {
    ...effect,
    ...(state.hidden ? { visible: false } : {}),
    ...(state.readOnly ? { enabled: false } : {}),
  }
}

/**
 * The effective field flags of a member: server `editable` (permissions, read-only members, $canWrite), view node read-only, appearance
 * and controller state. `required` is the member's own requirement or a controller's (never relaxed).
 */
export const effectiveField = (
  base: { editable: boolean; required: boolean; nodeReadOnly?: boolean },
  effect: AppearanceEffect,
  state: MemberState | undefined,
): { visible: boolean; readOnly: boolean; required: boolean } => {
  const merged = restrictEffect(effect, state)
  return {
    visible: merged.visible !== false,
    readOnly: !base.editable || !!base.nodeReadOnly || merged.enabled === false,
    required: base.required || !!state?.required,
  }
}

/** Whether a form value counts as empty for a controller's `required` (null, undefined, blank text). */
export const isEmptyValue = (value: unknown): boolean =>
  value === null || value === undefined || (typeof value === 'string' && value.trim() === '')
