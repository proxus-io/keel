import { keepPreviousData, useInfiniteQuery, useQuery } from '@tanstack/react-query'
import { crit } from '../../api/criteria'
import type { KeelClient } from '../../api/client'
import { keelKeys } from '../../api/hooks'
import type { Criteria, EntityMeta, QueryRequest, Row, RowsPage, Scalar, SortSpec } from '../../api/types'
import { useKeel } from '../../context'
import { formatValue } from '../../format'
import { displayMember, listColumns, type ListColumn } from '../../model'

/** Candidates of one reference member (POST /data/{entityId}/candidates/{member}) with the current values of its `dependsOn` members. */
export interface LookupSource {
  entityId: string
  member: string
  values: Record<string, Scalar>
}

/** Columns the dropdown shows at most (the popup shows every lookup column). */
export const DROPDOWN_COLUMNS = 3

/**
 * Columns of a lookup: the target's lookup view (`lookupView.columns`, trimmed by the server for the caller), readable ones only; without
 * a lookup view the display member. Empty when nothing readable remains (the key is shown then).
 */
export const lookupColumns = (target: EntityMeta): ListColumn[] => {
  const view = target.lookupView
  const columns = view ? listColumns(target, { id: view.id, columns: view.columns }).filter((c) => !c.series && (c.isReferencePath || c.member.canRead)) : []
  if (columns.length > 0) return columns
  const display = displayMember(target)
  return display?.canRead ? listColumns(target, { id: '', columns: [display.name] }) : []
}

/** Search over the text columns of a lookup (OR of case-insensitive contains); null when there is no text or no searchable column. */
export const lookupSearch = (columns: readonly ListColumn[], search: string): Criteria | null => {
  const text = search.trim()
  if (!text) return null
  const fields = columns.filter((c) => c.dataType === 'string' && (c.isReferencePath ? c.member.filterable && !!c.member.reference : c.filterable))
  return fields.length === 0 ? null : crit.or(...fields.map((c) => crit.contains(c.field, text)))
}

/** The rows request of a lookup: key + display + columns, searched, sorted (default: the first sortable column, then the key). */
export const lookupRequest = (target: EntityMeta, columns: readonly ListColumn[], search: string, sort: SortSpec | null, take: number): QueryRequest => {
  const select = new Set<string>()
  if (target.key) select.add(target.key)
  const display = displayMember(target)
  if (display?.canRead) select.add(display.name)
  for (const c of columns) select.add(c.field)
  const first = columns.find((c) => c.sortable)
  const order: SortSpec[] = sort ? [sort] : first ? [{ field: first.field }] : []
  if (target.key && !order.some((s) => s.field === target.key)) order.push({ field: target.key })
  const request: QueryRequest = { select: [...select], take, sort: order }
  const filter = lookupSearch(columns, search)
  if (filter) request.filter = filter
  return request
}

/** The text a row shows once selected: its display member, else the first column, else the key. */
export const rowLabel = (target: EntityMeta, columns: readonly ListColumn[], row: Row): string => {
  const display = displayMember(target)
  const text = (value: unknown, column?: ListColumn) =>
    value === null || value === undefined ? '' : column ? formatValue(value, column.dataType, column.member) : String(value)
  if (display?.canRead) {
    const value = text(row[display.name])
    if (value) return value
  }
  const first = columns[0]
  const shown = first ? text(row[first.field], first) : ''
  return shown || (target.key ? String(row[target.key] ?? '') : '')
}

/** A cell of a lookup row as text (dropdown and popup). */
export const cellText = (row: Row, column: ListColumn): string => {
  const value = row[column.field]
  return value === null || value === undefined ? '' : formatValue(value, column.dataType, column.member)
}

const fetchPage = (client: KeelClient, target: EntityMeta, source: LookupSource | null, request: QueryRequest, signal?: AbortSignal) =>
  source ? client.candidates(source.entityId, source.member, source.values, request, signal) : client.query<RowsPage>(target.id, request, signal)

/** Query key under the target entity, so creating / changing a target object (e.g. quick-create) refreshes open lookups. */
const lookupKey = (target: EntityMeta, source: LookupSource | null, request: QueryRequest, paged: boolean) =>
  [...keelKeys.entity(target.id), 'candidates', paged, source?.entityId ?? null, source?.member ?? null, source?.values ?? null, request] as const

/** One page of lookup rows (dropdown). */
export const useLookupRows = (target: EntityMeta | undefined, source: LookupSource | null, request: QueryRequest, enabled: boolean) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: target ? lookupKey(target, source, request, false) : ['keel', 'lookup-none'],
    queryFn: ({ signal }) => (target ? fetchPage(client, target, source, request, signal) : Promise.resolve<RowsPage>({ rows: [], next: null })),
    enabled: enabled && !!target,
    placeholderData: keepPreviousData,
    staleTime: 15_000,
  })
}

/** Keyset-paged lookup rows (popup). */
export const useLookupPages = (target: EntityMeta, source: LookupSource | null, request: QueryRequest, enabled: boolean) => {
  const { client } = useKeel()
  return useInfiniteQuery({
    queryKey: lookupKey(target, source, request, true),
    queryFn: ({ pageParam, signal }) => fetchPage(client, target, source, pageParam ? { ...request, after: pageParam } : request, signal),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.next ?? undefined,
    placeholderData: keepPreviousData,
    enabled,
  })
}

/** A form value as a data source parameter (scalars only; anything else counts as null). */
export const parameterValue = (value: unknown): Scalar =>
  typeof value === 'string' ? (value === '' ? null : value) : typeof value === 'number' || typeof value === 'boolean' ? value : null
