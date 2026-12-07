import type {
  AggregateFn,
  AggregateSpec,
  DataType,
  DetailViewMeta,
  EntityMeta,
  LayoutNodeMeta,
  ListViewMeta,
  MemberMeta,
  MetaDocument,
  Row,
} from './api/types'
import type { SeriesMeta } from './api/seriesTypes'

export const NUMERIC_TYPES: ReadonlySet<DataType> = new Set(['int32', 'int64', 'decimal', 'double'])
export const isNumeric = (t: DataType): boolean => NUMERIC_TYPES.has(t)

export const findEntity = (meta: MetaDocument | undefined, entityId: string): EntityMeta | undefined =>
  meta?.entities.find((e) => e.id === entityId)

export const memberByName = (entity: EntityMeta, name: string): MemberMeta | undefined =>
  entity.members.find((m) => m.name === name)

export const memberById = (entity: EntityMeta, id: string): MemberMeta | undefined => entity.members.find((m) => m.id === id)

export const keyMember = (entity: EntityMeta): MemberMeta | undefined =>
  entity.key ? memberByName(entity, entity.key) : undefined

export const displayMember = (entity: EntityMeta): MemberMeta | undefined =>
  entity.display ? memberByName(entity, entity.display) : undefined

/**
 * A list column derived from meta.listView: either a plain member or a reference display path ("Category.Name").
 * `field` is the name used for sort / group / select; `filterMember` the member a column filter targets.
 */
export interface ListColumn {
  id: string
  field: string
  caption: string
  /** The member the column belongs to (for a display path: the reference member, e.g. CategoryId). */
  member: MemberMeta
  /** Data type of the displayed value. */
  dataType: DataType
  isReferencePath: boolean
  sortable: boolean
  groupable: boolean
  filterable: boolean
  /** View default width in px (meta listView.widths). */
  width?: number
  /** View default footer total (meta listView.summaries). */
  summary?: AggregateFn
  /** Hidden until the user shows it (meta listView.hiddenColumns); still in the column chooser. */
  initiallyHidden?: boolean
  /**
   * A latest-value column of a bound time-series property (`[TimeSeries]`): the value is read from `POST /api/series/latest` for the
   * rendered rows, not from the row, so the column is neither sortable, filterable, groupable, exported nor totalled.
   */
  series?: SeriesMeta
}

export const listColumns = (entity: EntityMeta, view: ListViewMeta = entity.listView): ListColumn[] => {
  const columns: ListColumn[] = []
  const hidden = new Set(view.hiddenColumns ?? [])
  const extra = (name: string) => ({
    ...(view.widths?.[name] !== undefined ? { width: view.widths[name] } : {}),
    ...(view.summaries?.[name] !== undefined ? { summary: view.summaries[name] } : {}),
    ...(hidden.has(name) ? { initiallyHidden: true } : {}),
  })
  for (const name of view.columns) {
    const direct = memberByName(entity, name)
    if (direct) {
      columns.push({
        ...extra(name),
        id: name,
        field: name,
        caption: view.captions?.[name] ?? direct.caption,
        member: direct,
        dataType: direct.dataType,
        isReferencePath: false,
        sortable: direct.sortable,
        groupable: direct.groupable && direct.dataType !== 'json',
        filterable: direct.filterable && direct.dataType !== 'json',
      })
      continue
    }
    const reference = entity.members.find((m) => m.lookupPath === name)
    if (!reference) {
      const series = entity.series?.find((s) => s.name === name && !s.rollup)
      if (series) columns.push({ ...extra(name), ...seriesColumn(series), caption: view.captions?.[name] ?? series.caption })
      continue
    }
    columns.push({
      ...extra(name),
      id: name,
      field: name,
      caption: view.captions?.[name] ?? reference.caption,
      member: reference,
      dataType: 'string',
      isReferencePath: true,
      sortable: reference.sortable,
      groupable: reference.groupable,
      filterable: reference.filterable && !!reference.reference,
    })
  }
  return columns
}

/** The column of a bound time-series property: a synthetic read-only `double` member (unit from the series), no query features. */
const seriesColumn = (s: SeriesMeta): Omit<ListColumn, 'caption'> => ({
  id: s.name,
  field: s.name,
  member: {
    id: `series:${s.name}`, name: s.name, caption: s.caption, dataType: 'double', order: 0, required: false, nullable: true,
    filterable: false, sortable: false, groupable: false, canRead: true, canWrite: false, canCreate: false, readOnly: true,
    ...(s.unit ? { unit: s.unit } : {}),
  },
  dataType: 'double',
  isReferencePath: false,
  sortable: false,
  groupable: false,
  filterable: false,
  series: s,
})

/**
 * Members shown on the detail view, in layout order: readable (key excluded by the server layout). Without a layout (older servers,
 * synthetic popup views) hidden members are skipped; with one, the layout decides (a view may place a hidden member).
 */
export const detailMembers = (entity: EntityMeta, view: DetailViewMeta = entity.detailView): MemberMeta[] =>
  view.items
    .map((id) => memberById(entity, id))
    .filter((m): m is MemberMeta => !!m && m.canRead && (!!view.layout || !m.hidden))

/** The layout of a detail view; synthesized as a flat 2-column root from `items` when the server sent none. */
export const layoutOf = (entity: EntityMeta, view: DetailViewMeta = entity.detailView): LayoutNodeMeta => {
  if (view.layout) return view.layout
  const wide = (m: MemberMeta) => m.dataType === 'json' || (m.dataType === 'string' && (m.maxLength === undefined || m.maxLength > 250))
  return {
    type: 'root',
    id: '$root',
    columns: 2,
    children: view.items.flatMap((id) => {
      const m = memberById(entity, id)
      return m ? [{ type: 'item' as const, id: m.name, member: m.id, ...(wide(m) ? { span: 2 } : {}) }] : []
    }),
  }
}

/** Every node of a layout, depth first. */
export const layoutNodes = (node: LayoutNodeMeta): LayoutNodeMeta[] => [node, ...(node.children ?? []).flatMap(layoutNodes)]

/** The list view to show: a named list view by id (`?view=`), else the default. Unknown ids fall back to the default. */
export const findListView = (entity: EntityMeta, viewId?: string | null): ListViewMeta => {
  if (!viewId || viewId === entity.listView.id) return entity.listView
  const named = entity.views?.find((v): v is ListViewMeta & { kind: 'list'; name: string } => (v.id === viewId || v.name === viewId) && v.kind === 'list')
  return named ?? entity.listView
}

/** The detail view to show: a named detail view by id or name (`?view=Quick`), else the default. Unknown ids fall back to the default. */
export const findDetailView = (entity: EntityMeta, viewId?: string | null): DetailViewMeta => {
  if (!viewId || viewId === entity.detailView.id) return entity.detailView
  const named = entity.views?.find((v): v is DetailViewMeta & { kind: 'detail'; name: string } => (v.id === viewId || v.name === viewId) && v.kind === 'detail')
  return named ?? entity.detailView
}

export type FormMode = 'create' | 'edit'

/** Per-object capability columns of GET /api/data/{entity}/{id}: the caller's object-level Write / Delete predicates. */
export const CAN_WRITE = '$canWrite'
export const CAN_DELETE = '$canDelete'

/**
 * Whether the caller may update this object: type-level Write (meta.operations) and, for a loaded object, its `$canWrite`
 * (object criteria such as "own products only"). An object without the column (e.g. a PATCH response) falls back to the type.
 */
export const canWriteObject = (entity: EntityMeta, object: Row | null | undefined): boolean =>
  entity.operations.write && object?.[CAN_WRITE] !== false

/** Like {@link canWriteObject} for Delete (`$canDelete`). */
export const canDeleteObject = (entity: EntityMeta, object: Row | null | undefined): boolean =>
  entity.operations.delete && object?.[CAN_DELETE] !== false

/**
 * Whether the current caller may change the member in the given mode (meta.canWrite / canCreate, readOnly, operations) — in
 * edit mode also of this particular object (`$canWrite`), so a form outside the caller's write scope renders read-only.
 */
export const isEditable = (entity: EntityMeta, member: MemberMeta, mode: FormMode, object?: Row | null): boolean => {
  if (member.readOnly || member.isKey) return false
  return mode === 'create' ? entity.operations.create && member.canCreate : canWriteObject(entity, object) && member.canWrite
}

/** Aggregates for grouped lists: Sum of every readable numeric (non-key, non-reference) column. */
export const sumAggregates = (columns: readonly ListColumn[]): AggregateSpec[] =>
  columns
    .filter((c) => !c.isReferencePath && isNumeric(c.dataType) && !c.member.isKey && !c.member.reference && c.member.canRead)
    .map((c) => ({ field: c.field, fn: 'sum' as const }))

/** Field used to count rows (totals): the key, or for telemetry the time member. */
export const countField = (entity: EntityMeta): string | null => entity.key ?? entity.time ?? null
