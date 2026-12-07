import { useNavigate } from '@tanstack/react-router'
import { useEffect } from 'react'
import type { FieldErrors, FieldValues, Resolver, UseFormReturn } from 'react-hook-form'
import type { EntityMeta, Row } from '../api/types'
import { t } from '../i18n/i18n'
import { showCancelled, useControllerRuntime, useControllerSnapshot } from './ControllerScope'
import type { ControllerHost, ControllerRuntime } from './runtime'
import type { ControllerSnapshot } from './types'

export interface DetailControllersOptions<V extends FieldValues> {
  /** The view's runtime, created before the form (its resolver reads the controllers' required members). */
  runtime: ControllerRuntime
  entity: EntityMeta
  /** Full id of the shown detail view. */
  viewId: string
  mode: 'create' | 'edit'
  form: UseFormReturn<V>
  /** The loaded object (edit mode). */
  current: Row | null
  /** The form holds the loaded object / the create defaults. */
  ready: boolean
  refresh: () => void
}

export interface DetailControllers {
  snapshot: ControllerSnapshot
  /** Runs the controllers' `saving` (before validation); false when one cancelled (its message is shown). */
  saving: () => Promise<boolean>
  saved: (object: Row) => void
}

/**
 * Wires a detail form to its controllers: activation per view instance, objectChanged from user edits (RHF `watch` events of type
 * 'change'; loads and resets only refresh the previous values), currentObjectChanged when the loaded object (or the create form's
 * defaults) arrives or switches, setValue through the form (dirty, touched, validation), saving / saved.
 */
export function useDetailControllers<V extends FieldValues>(o: DetailControllersOptions<V>): DetailControllers {
  const navigate = useNavigate()
  const { form, current, mode } = o
  const runtime = useControllerRuntime(
    { kind: 'detail', id: o.viewId, entity: o.entity, mode },
    detailHost(form, current, o.refresh, (path) => void navigate({ to: path })),
    o.runtime,
  )
  const snapshot = useControllerSnapshot(runtime)

  useEffect(() => watchObjectChanges(form, runtime), [form, runtime])

  const entityKey = o.entity.key
  const objectKey = !o.ready ? null : mode === 'create' ? 'new' : current && entityKey ? String(current[entityKey]) : null
  useEffect(() => {
    if (objectKey === null) return
    runtime.currentObjectChanged({ ...(current ?? {}), ...(form.getValues() as Row) })
    // fires when the object identity changes (not on every refetch of the same object)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [runtime, objectKey, o.viewId, mode])

  return {
    snapshot,
    saving: async () => {
      if (!runtime.handles('saving')) return true
      const outcome = await runtime.saving(mode, { ...(current ?? {}), ...(form.getValues() as Row) })
      showCancelled(outcome, t('controllers.saveCancelled'))
      return outcome.ok
    },
    saved: (object) => runtime.saved({ mode, object }),
  }
}

/** The detail form as controllers see it: values over the loaded object, setValue like a user edit (dirty, touched, validation). */
export const detailHost = <V extends FieldValues>(
  form: Pick<UseFormReturn<V>, 'getValues' | 'setValue' | 'getFieldState' | 'formState'>,
  current: Row | null,
  refresh: () => void,
  navigate: (path: string) => void,
): Omit<ControllerHost, 'api' | 'notify'> => ({
  getObject: () => ({ ...(current ?? {}), ...(form.getValues() as Row) }),
  getSelection: () => (current ? [current] : []),
  getValue: (member) => form.getValues(member as never),
  setValue: (member, value) => {
    const validate = !!form.formState?.isSubmitted || !!form.getFieldState(member as never).error
    form.setValue(member as never, value as never, { shouldDirty: true, shouldTouch: true, shouldValidate: validate })
  },
  refresh,
  navigate,
})

/**
 * Feeds user edits of top-level members to `runtime.objectChanged` (RHF `watch` events of type 'change', i.e. editor onChange);
 * loads, resets and programmatic setValue calls only refresh the previous values (ctx.setValue reports its change itself).
 * Returns the unsubscribe function.
 */
export const watchObjectChanges = <V extends FieldValues>(form: Pick<UseFormReturn<V>, 'watch' | 'getValues'>, runtime: ControllerRuntime): (() => void) => {
  let previous: Record<string, unknown> = { ...(form.getValues() as Record<string, unknown>) }
  const subscription = form.watch((values, { name, type }) => {
    const before = previous
    previous = { ...(values as Record<string, unknown>) }
    if (type !== 'change' || !name || name.includes('.')) return
    runtime.objectChanged({ member: name, value: (values as Record<string, unknown>)[name], previous: before[name] })
  })
  return () => subscription.unsubscribe()
}

/**
 * Adds the controllers' `required` members to a resolver: an empty value of a member a controller made required (and did not hide)
 * is a field error; the base resolver's own error of a field wins.
 */
export const withControllerRequired = <V extends FieldValues>(base: Resolver<V>, runtime: ControllerRuntime): Resolver<V> =>
  async (values, context, options) => {
    const result = await base(values, context, options)
    const extra = runtime.requiredErrors(values as Record<string, unknown>)
    const names = Object.keys(extra)
    if (names.length === 0) return result
    const errors: Record<string, unknown> = {}
    for (const name of names) errors[name] = { type: 'required', message: extra[name] }
    return { values: {}, errors: { ...errors, ...result.errors } as FieldErrors<V> }
  }
