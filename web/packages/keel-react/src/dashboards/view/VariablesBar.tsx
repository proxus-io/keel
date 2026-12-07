// Variables bar: object variables (options = readable objects of the entity by their display member, through the regular entity
// query API; chained to a parent variable; multi; "All"), choice and text variables. Reports the effective values (All = "$__all",
// resolved by the server) to the page, which sends them with each query batch.

import { Group, MultiSelect, Select, TextInput } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import type { Criteria } from '../../api/criteriaTypes'
import { useEntityMeta } from '../../api/hooks'
import { useKeel } from '../../context'
import { t } from '../../i18n/i18n'
import { displayMember, keyMember } from '../../model'
import { substituteParams } from '../data/live'
import { localText } from '../format/fieldConfig'
import { ALL_VARIABLE_VALUE } from '../model/wire'
import type { ChoiceVariable, DashboardVariable, ObjectVariable, TextVariable } from '../model/doc'

/** The value meaning "every option" (sent as is: the server removes the condition). */
export const ALL = ALL_VARIABLE_VALUE

const MAX_OPTIONS = 500

/** Effective values of a selection: All stays ["$__all"]; unknown ids are dropped once the options are known. */
export const effectiveValues = (selected: readonly string[], options: readonly string[] | null): string[] => {
  if (selected.includes(ALL)) return [ALL]
  return options ? selected.filter((v) => options.includes(v)) : [...selected]
}

/** The initial selection of a variable (URL values win over the declared default). */
export const initialSelection = (v: DashboardVariable, fromUrl: string[] | undefined, options: readonly string[] | null): string[] => {
  if (fromUrl?.length) return fromUrl
  if (v.kind === 'text') return v.default ? [v.default] : []
  const d = v.default
  if (d === 'all') return [ALL]
  if (d === 'first') return options?.[0] ? [options[0]] : []
  if (Array.isArray(d) && d.length) return v.multi ? d : d.slice(0, 1)
  if (v.kind === 'choice') return v.options[0] ? [v.options[0].value] : []
  return options?.[0] ? [options[0]] : []
}

interface VariableProps<V extends DashboardVariable> {
  variable: V
  selected: string[] | undefined
  urlValues: string[] | undefined
  effective: Record<string, string[]>
  onSelect: (name: string, values: string[]) => void
  onEffective: (name: string, values: string[]) => void
}

function ObjectVariableControl({ variable: v, selected, urlValues, effective, onSelect, onEffective }: VariableProps<ObjectVariable>) {
  const { client } = useKeel()
  const { entity } = useEntityMeta(v.entity)
  const key = entity ? keyMember(entity)?.name : undefined
  const display = entity ? (displayMember(entity)?.name ?? key) : undefined
  const parentValues = v.parent ? effective[v.parent] : undefined
  const filters: unknown[] = []
  if (v.filter) filters.push(substituteParams(v.filter, effective))
  if (v.parent && v.parentMember && !parentValues?.includes(ALL)) filters.push({ field: v.parentMember, op: 'in', values: parentValues ?? [] })
  const filter = (filters.length === 0 ? null : filters.length === 1 ? filters[0] : { and: filters }) as Criteria | null
  const options = useQuery({
    queryKey: ['keel', 'entity', v.entity, 'rows', 'dashboard-variable', filter, key, display],
    queryFn: ({ signal }) => client.rows(entity!, { filter, select: [...new Set([key!, display!])], sort: display ? [{ field: display }] : [], take: MAX_OPTIONS }, signal),
    enabled: !!entity && !!key && (!v.parent || parentValues !== undefined),
    staleTime: 60_000,
  })
  const items = (options.data?.rows ?? []).map((r) => ({ value: String(r[key!] ?? ''), label: String(r[display!] ?? r[key!] ?? '') })).filter((o) => o.value)
  const ids = options.data ? items.map((i) => i.value) : null
  const current = selected ?? (ids ? initialSelection(v, urlValues, ids) : urlValues ?? [])
  const effectiveNow = JSON.stringify(effectiveValues(current, ids))
  useEffect(() => {
    if (ids === null && !v.parent) return
    onEffective(v.name, JSON.parse(effectiveNow) as string[])
  }, [effectiveNow, v.name, ids === null])
  const data = v.includeAll ? [{ value: ALL, label: t('common.all') }, ...items] : items
  const label = localText(v.label) || v.name
  const common = { size: 'xs' as const, label, data, searchable: true, nothingFoundMessage: t('common.noMatches'), disabled: !entity, 'data-testid': `keel-dash-var-${v.name}`, className: 'keel-dash-var' }
  return v.multi ? (
    <MultiSelect {...common} value={current} maxValues={MAX_OPTIONS} clearable
      onChange={(values) => onSelect(v.name, values.includes(ALL) && !current.includes(ALL) ? [ALL] : values.filter((x) => x !== ALL || values.length === 1))} />
  ) : (
    <Select {...common} value={current[0] ?? null} allowDeselect={false} onChange={(value) => onSelect(v.name, value ? [value] : [])} />
  )
}

function ChoiceVariableControl({ variable: v, selected, urlValues, onSelect, onEffective }: VariableProps<ChoiceVariable>) {
  const ids = v.options.map((o) => o.value)
  const current = selected ?? initialSelection(v, urlValues, ids)
  const effectiveNow = JSON.stringify(effectiveValues(current, ids))
  useEffect(() => onEffective(v.name, JSON.parse(effectiveNow) as string[]), [effectiveNow, v.name])
  const data = v.options.map((o) => ({ value: o.value, label: localText(o.label) || o.value }))
  const label = localText(v.label) || v.name
  return v.multi ? (
    <MultiSelect size="xs" label={label} data={data} value={current} onChange={(values) => onSelect(v.name, values)} className="keel-dash-var" data-testid={`keel-dash-var-${v.name}`} />
  ) : (
    <Select size="xs" label={label} data={data} value={current[0] ?? null} allowDeselect={false} onChange={(value) => onSelect(v.name, value ? [value] : [])}
      className="keel-dash-var" data-testid={`keel-dash-var-${v.name}`} />
  )
}

function TextVariableControl({ variable: v, selected, urlValues, onSelect, onEffective }: VariableProps<TextVariable>) {
  const current = selected ?? initialSelection(v, urlValues, null)
  const [draft, setDraft] = useState(current[0] ?? '')
  const committed = JSON.stringify(current)
  useEffect(() => onEffective(v.name, JSON.parse(committed) as string[]), [committed, v.name])
  return (
    <TextInput size="xs" label={localText(v.label) || v.name} value={draft} onChange={(e) => setDraft(e.currentTarget.value)} className="keel-dash-var"
      onBlur={() => onSelect(v.name, draft ? [draft] : [])} onKeyDown={(e) => e.key === 'Enter' && onSelect(v.name, draft ? [draft] : [])}
      data-testid={`keel-dash-var-${v.name}`} />
  )
}

export function VariablesBar({ variables, selected, urlValues, effective, onSelect, onEffective }: {
  variables: readonly DashboardVariable[]
  selected: Record<string, string[]>
  urlValues: Record<string, string[]>
  effective: Record<string, string[]>
  onSelect: (name: string, values: string[]) => void
  onEffective: (name: string, values: string[]) => void
}) {
  const shown = variables.filter((v) => !v.hidden)
  if (variables.length === 0) return null
  return (
    <Group gap="sm" align="flex-end" wrap="wrap" className="keel-dash-vars" data-testid="keel-dash-variables" display={shown.length === 0 ? 'none' : undefined}>
      {variables.map((v) => {
        const props = { selected: selected[v.name], urlValues: urlValues[v.name], effective, onSelect, onEffective }
        const control = v.kind === 'object' ? <ObjectVariableControl variable={v} {...props} />
          : v.kind === 'choice' ? <ChoiceVariableControl variable={v} {...props} />
            : <TextVariableControl variable={v} {...props} />
        return v.hidden ? <div key={v.name} hidden>{control}</div> : <div key={v.name}>{control}</div>
      })}
    </Group>
  )
}
