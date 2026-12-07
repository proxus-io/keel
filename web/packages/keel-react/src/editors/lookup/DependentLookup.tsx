import { notifications } from '@mantine/notifications'
import { useEffect, useRef } from 'react'
import { useFormState, useWatch, type Control } from 'react-hook-form'
import type { MemberMeta, Row, Scalar } from '../../api/types'
import { t } from '../../i18n/i18n'
import { isNumeric } from '../../model'
import type { EditorProps } from '../../registry/registry'
import { fromFormValue, type FormValue, type FormValues } from '../../schema/formValues'
import { ReferenceLookup } from '../LookupEditor'
import { parameterValue, type LookupSource } from './lookupData'

/** Data source parameter values from form values (or a row), converted per member type (a member the caller cannot see is null). */
export const parameterValues = (members: readonly MemberMeta[], names: readonly string[], values: readonly unknown[]): Record<string, Scalar> => {
  const result: Record<string, Scalar> = {}
  names.forEach((name, i) => {
    const member = members.find((m) => m.name === name)
    const value = member ? parameterValue(fromFormValue(member, values[i] as FormValue | undefined)) : null
    const numeric = member && (isNumeric(member.dataType) || member.dataType === 'enum')
    result[name] = numeric && typeof value === 'string' ? (Number.isFinite(Number(value)) ? Number(value) : null) : value
  })
  return result
}

/**
 * A reference with a data source (`dataSource.dependsOn`): its candidates are computed by the server from the current values of the
 * parameter members (the server validates the saved value again; this is convenience only). Inside a form the parameters are watched
 * live and a user change of a parameter clears the (now possibly invalid) value; elsewhere (grid cells) the row's values are used.
 */
export function DependentLookupEditor(p: EditorProps & { control: Control<FormValues> | null }) {
  if (p.control) return <WatchedLookup {...p} control={p.control} />
  const names = p.member.dataSource?.dependsOn ?? []
  const row: Row = p.object ?? {}
  return <ReferenceLookup {...p} source={sourceOf(p, parameterValues(p.entity.members, names, names.map((n) => row[n])))} />
}

const sourceOf = (p: EditorProps, values: Record<string, Scalar>): LookupSource => ({ entityId: p.entity.id, member: p.member.name, values })

function WatchedLookup(p: EditorProps & { control: Control<FormValues> }) {
  const names = p.member.dataSource?.dependsOn ?? []
  const watched = useWatch({ control: p.control, name: names }) as unknown[]
  const { dirtyFields } = useFormState({ control: p.control, name: names })
  const values = parameterValues(p.entity.members, names, watched)
  const key = JSON.stringify(values)
  const parentDirty = names.some((n) => !!(dirtyFields as Record<string, unknown>)[n])
  const captions = names.map((n) => p.entity.members.find((m) => m.name === n)?.caption ?? n).join(', ')
  const empty = names.length > 0 && names.every((n) => values[n] === null)
  const hasValue = typeof p.value === 'string' && p.value !== ''
  const { onChange } = p
  const caption = p.label
  const previous = useRef<string | null>(null)

  // A parameter the user changed (not a form reset / load) invalidates the selected value: clear it, the user picks again.
  useEffect(() => {
    const before = previous.current
    previous.current = key
    if (before === null || before === key || !parentDirty || !hasValue) return
    onChange(null)
    notifications.show({ color: 'gray', message: t('lookup.cleared', { caption, fields: captions }) })
  }, [key, parentDirty, hasValue, onChange, caption, captions])

  return (
    <ReferenceLookup
      {...p}
      source={sourceOf(p, values)}
      placeholder={empty && !p.readOnly ? t('lookup.dependsOn', { fields: captions }) : undefined}
    />
  )
}
