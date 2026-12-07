import { Grid, SegmentedControl, Stack, Text } from '@mantine/core'
import { useDebouncedValue, useLocalStorage } from '@mantine/hooks'
import { useTable, type SortingState, type Updater } from '@tanstack/react-table'
import { useNavigate } from '@tanstack/react-router'
import { useEffect, useMemo, useState } from 'react'
import { toggleAll, toggleSelection } from '../../actions/actions'
import { useVariants } from '../../api/hooks'
import type { Row, SortSpec, ViewVariant } from '../../api/types'
import { findListView, listColumns, sumAggregates } from '../../model'
import type { ListViewProps } from '../../registry/registry'
import { paths } from '../../shell/paths'
import { ActionBar } from '../common/ActionBar'
import { ProblemAlert } from '../common/ProblemAlert'
import { Slot } from '../common/Slot'
import { TelemetryChart } from '../telemetry/TelemetryChart'
import { TelemetryStats } from '../telemetry/TelemetryStats'
import { DEFAULT_PRESET, presetRange, refreshedRange } from '../telemetry/timeRange'
import { TimeRangePicker, type TimeRangeValue } from '../telemetry/TimeRangePicker'
import { chartsOf } from '../trend/trendModel'
import { TrendView } from '../trend/TrendView'
import { isValidFilter } from './ColumnFilterControl'
import { buildColumnDefs, gridFeatures } from './columns'
import { buildFilter, canSearch, type ColumnFilter, type ColumnFilters } from './filterModel'
import { GridTable, type Density } from './GridTable'
import { useKeelTheme } from '../../theme/KeelThemeProvider'
import { ExportMenu } from './ExportMenu'
import { scheduleExport } from '../../schedules/scheduleModel'
import { canImport, ImportButton } from '../import/ImportButton'
import { BulkActions } from '../bulk/BulkActions'
import { canBulkDelete, canBulkEdit } from '../bulk/bulkModel'
import { canExport, exportRequest } from './exportRequest'
import { ListToolbar } from './ListToolbar'
import { useListData } from './useListData'
import { TreeTable } from './TreeTable'
import { LatestValuesProvider } from '../series/LatestValues'
import { VariantMenu } from './VariantMenu'
import { crit } from '../../api/criteria'
import { applyState, captureState } from './variants'
import { useFilterScope } from './filterBuilder/filterScope'
import { compileFilter, filterFields, type FilterGroup } from './filterBuilder/filterTree'
import { clampWidth, dropColumn, effectiveTotals, emptyLayout, mergeOrder, normalizeLayout, orderedColumns, pinSide, totalsSpecs, type GridLayout } from './gridLayout'
import { t } from '../../i18n/i18n'
import { useUiSettings } from '../../settings/SettingsProvider'
import { useBoardChoice } from '../kanban/BoardSwitch'
import { KanbanBoard } from '../kanban/KanbanBoard'
import { ObjectSetMenu } from '../../objectSets/ObjectSetMenu'
import { setFromSearch, withSet } from '../../objectSets/objectSetModel'
import { ControllerRuntime } from '../../controllers/runtime'
import { ControllerScope, useControllerSnapshot } from '../../controllers/ControllerScope'
import { ClientActions } from '../../controllers/ClientActions'
import { controllerHiddenColumns, useListControllers, withoutForced } from '../../controllers/useListControllers'

/** Rows per keyset page by default (the user's setting `list.pageSize` overrides it). */
export const PAGE_SIZE = 200

/**
 * Model-driven list: columns from meta.listView, server-side sorting (multi), column filters and search compiled to the
 * criteria AST, keyset infinite scrolling, single-level server-side grouping with lazily loaded groups, column visibility
 * and density. Telemetry entities add a mandatory time range, a chart of the loaded rows and grouped statistics.
 */
export function ListView({ entity, nested, viewId }: ListViewProps) {
  'use no memo' // owns a TanStack Table instance (a stable object read through methods); see GridTable.
  const navigate = useNavigate()
  const pageSize = useUiSettings().pageSize
  const telemetry = entity.kind === 'telemetry' && !nested
  const view = findListView(entity, viewId)
  const hiddenKey = nested?.hiddenMembers?.join('|') ?? ''
  const columns = useMemo(
    () => listColumns(entity, view).filter((c) => !hiddenKey.split('|').includes(c.member.name)),
    [entity, view, hiddenKey],
  )
  const columnDefs = useMemo(() => buildColumnDefs(columns, entity), [columns, entity])
  // Initial sort: the view's (meta listView.sort), else for telemetry the time member, newest first.
  const initialSorting = (): SortingState => {
    const fromView = (view.sort ?? []).filter((s) => columns.some((c) => c.id === s.field)).map((s) => ({ id: s.field, desc: !!s.desc }))
    if (fromView.length > 0) return fromView
    return telemetry && entity.time && columns.some((c) => c.id === entity.time) ? [{ id: entity.time, desc: true }] : []
  }
  const initialGroupBy = () => (!nested && view.groupBy && columns.some((c) => c.field === view.groupBy && c.groupable) ? view.groupBy : null)
  const [sorting, setSorting] = useState<SortingState>(initialSorting)
  const defaultVisibility = useMemo(() => Object.fromEntries(columns.filter((c) => c.initiallyHidden).map((c) => [c.id, false])), [columns])
  const [visibility, setVisibility] = useLocalStorage<Record<string, boolean>>({
    key: nested ? `keel.columns:${view.id}@${nested.source.collection}` : `keel.columns:${view.id}`,
    defaultValue: defaultVisibility,
    getInitialValueInEffect: false,
  })
  // The user's explicit choice wins; otherwise the theme preset's default (compact / touch), else standard.
  const [chosenDensity, setDensity] = useLocalStorage<Density | null>({ key: 'keel.density', defaultValue: null, getInitialValueInEffect: false })
  const themeDensity = useKeelTheme()?.resolved.density
  const density: Density = chosenDensity ?? themeDensity ?? 'standard'
  // Widths, order, frozen columns and footer totals: kept on the device per view (like visibility) and saved in variants.
  const [storedLayout, setStoredLayout] = useLocalStorage<GridLayout>({
    key: nested ? `keel.layout:${view.id}@${nested.source.collection}` : `keel.layout:${view.id}`,
    defaultValue: emptyLayout(),
    getInitialValueInEffect: false,
  })
  const layout = useMemo(() => normalizeLayout(storedLayout), [storedLayout])
  const setLayout = (next: GridLayout) => setStoredLayout(next)
  const updateLayout = <K extends 'sizing' | 'order' | 'pinning'>(part: K, clean: (v: GridLayout[K]) => GridLayout[K]) =>
    (updater: Updater<GridLayout[K]>) =>
      setStoredLayout((prev) => {
        const current = normalizeLayout(prev)
        const value = typeof updater === 'function' ? (updater as (old: GridLayout[K]) => GridLayout[K])(current[part]) : updater
        return { ...current, [part]: clean(value) }
      })
  const [filters, setFilters] = useState<ColumnFilters>({})
  // "Open in list" of an object set (`?set=Name`): starts with that set as the advanced filter, instead of the default variant.
  const [fromUrl] = useState(() => (nested || typeof window === 'undefined' ? null : setFromSearch(window.location.search)))
  const [advanced, setAdvanced] = useState<FilterGroup | null>(() => (fromUrl ? withSet(null, { name: fromUrl, caption: fromUrl }) : null))
  const [searchInput, setSearchInput] = useState('')
  const [search] = useDebouncedValue(searchInput, 300)
  const [groupBy, setGroupBy] = useState<string | null>(initialGroupBy)
  // Saved views (variants): top-level, non-telemetry lists only. Data loading waits for the variant list so a default variant
  // is applied before the first query.
  const variantsEnabled = !nested && !telemetry
  const variants = useVariants(view.id, variantsEnabled)
  const [variant, setVariant] = useState<ViewVariant | null>(null)
  const [variantsSettled, setVariantsSettled] = useState(!variantsEnabled)
  const [selection, setSelection] = useState<{ keys: Set<string>; anchor: string | null }>(() => ({ keys: new Set(), anchor: null }))
  const [time, setTime] = useState<TimeRangeValue>(() => ({ preset: DEFAULT_PRESET, range: presetRange(DEFAULT_PRESET) }))

  // Column filters, search and the advanced (AND / OR / NOT) filter are ANDed; the server re-checks every field.
  const scope = useFilterScope(entity)
  const filter = useMemo(
    () => crit.and(buildFilter(entity, columns, filters, search), compileFilter(advanced, filterFields(entity), scope)),
    [entity, columns, filters, search, advanced, scope],
  )

  const applyVariant = (v: ViewVariant | null) => {
    setVariant(v)
    const s = v
      ? applyState(v.state, columns, defaultVisibility, filterFields(entity), scope)
      : { sorting: initialSorting(), visibility: defaultVisibility, filters: {}, search: '', groupBy: initialGroupBy(), advanced: null }
    setSorting(s.sorting)
    setVisibility(s.visibility)
    setFilters(s.filters)
    setAdvanced(s.advanced ?? null)
    setSearchInput(s.search)
    setGroupBy(s.groupBy)
    setLayout(s.layout ?? emptyLayout())
  }
  const variantsDone = variants.isSuccess || variants.isError
  useEffect(() => {
    if (variantsSettled || !variantsDone) return
    setVariantsSettled(true)
    const preferred = variants.data?.find((v) => v.isDefault)
    if (preferred && !fromUrl) applyVariant(preferred)
    // runs once, when the variant list first settles
  }, [variantsDone, variantsSettled])
  const sort = useMemo<SortSpec[]>(
    () =>
      sorting.flatMap((s) => {
        const column = columns.find((c) => c.id === s.id)
        return column ? [{ field: column.field, desc: s.desc }] : []
      }),
    [sorting, columns],
  )
  // View controllers (registry.registerController): their state store, read before the selection exists; hidden members hide columns.
  const [controllerRuntime] = useState(() => new ControllerRuntime())
  const controllerState = useControllerSnapshot(controllerRuntime)
  const forcedHidden = controllerHiddenColumns(columns, controllerState.members)
  const gridVisibility = { ...visibility, ...forcedHidden }
  const visibleColumns = columns.filter((c) => gridVisibility[c.id] !== false)
  const visibleKey = visibleColumns.map((c) => c.id).join('|')
  // Footer totals of the visible columns (the user's, else the view's `summaries`), computed by the server over the filtered set.
  const totalFns = effectiveTotals(visibleColumns, layout)
  const totals = totalsSpecs(visibleColumns, totalFns)
  const groupAggregates = useMemo(
    () => (groupBy ? sumAggregates(columns.filter((c) => visibleKey.split('|').includes(c.id))) : []),
    [groupBy, columns, visibleKey],
  )
  const key = entity.key
  const rowKey = useMemo(() => (key ? (row: Row) => String(row[key]) : (_: Row, index: number) => String(index)), [key])

  // Tree entities: a lazily expanded tree by default; filters, search and grouping need the flat list (they span levels).
  const treeCapable = !!entity.hierarchy && !!entity.key && !nested && !telemetry
  const [treeMode, setTreeMode] = useLocalStorage<boolean>({ key: `keel.tree:${view.id}`, defaultValue: true, getInitialValueInEffect: false })
  const showTree = treeCapable && treeMode && Object.keys(filters).length === 0 && !advanced && !search.trim() && !groupBy
  // Telemetry lists: rows (grid, page chart, stats) or the trend view of the whole range (server-side buckets).
  const [trendMode, setTrendMode] = useLocalStorage<boolean>({ key: `keel.trend:${view.id}`, defaultValue: false, getInitialValueInEffect: false })
  const showTrend = telemetry && trendMode && chartsOf(entity).length > 0
  // Kanban boards ([Kanban]): the grid / board switch; a board pages its own columns (the flat rows are not loaded).
  const boards = useBoardChoice(entity, view.id, !nested && !telemetry)
  const data = useListData({
    entity,
    filter,
    sort,
    groupBy,
    groupAggregates,
    timeRange: telemetry ? time.range : null,
    pageSize,
    rowKey,
    source: nested?.source ?? null,
    totals,
    enabled: variantsSettled && !showTrend,
    rowsEnabled: !showTree && !boards.board,
  })

  const columnOrder = useMemo(() => (layout.order.length > 0 ? mergeOrder(layout.order, columns) : []), [layout.order, columns])
  const table = useTable({
    features: gridFeatures,
    columns: columnDefs,
    data: data.rows,
    state: {
      sorting,
      columnVisibility: gridVisibility,
      columnSizing: layout.sizing,
      columnOrder,
      columnPinning: layout.pinning,
    },
    onSortingChange: setSorting,
    onColumnVisibilityChange: (updater) =>
      setVisibility((prev) => withoutForced(prev, typeof updater === 'function' ? updater({ ...prev, ...forcedHidden }) : updater, forcedHidden)),
    onColumnSizingChange: updateLayout('sizing', (v) => Object.fromEntries(Object.entries(v).map(([id, w]) => [id, clampWidth(w)]))),
    onColumnOrderChange: updateLayout('order', (v) => mergeOrder(v, columns)),
    onColumnPinningChange: updateLayout('pinning', (v) => ({ start: [...(v.start ?? [])], end: [...(v.end ?? [])] })),
    columnResizeMode: 'onChange',
    enableColumnResizing: true,
    manualSorting: true,
    sortDescFirst: false,
    enableMultiSort: true,
    maxMultiSortColCount: 16,
    getRowId: (row, index) => (key ? String(row[key]) : String(index)),
  })

  // Refresh / Retry: a relative preset ("Last 24 hours") is re-anchored to now so new readings appear — the new range is a new
  // query, fetched automatically; otherwise the current query is refetched.
  const refresh = () => {
    const range = telemetry ? refreshedRange(time) : null
    if (range) setTime({ preset: time.preset, range })
    else void data.refresh()
  }

  const setFilter = (columnId: string, f: ColumnFilter | undefined) => {
    if (!isValidFilter(f)) return
    setFilters((prev) => {
      const next = { ...prev }
      if (f) next[columnId] = f
      else delete next[columnId]
      return next
    })
  }

  // Telemetry chart: the current (most recently loaded) keyset page, or the loaded rows of expanded groups.
  const pages = data.flat.data?.pages
  const chartRows = groupBy ? data.rows : (pages?.[pages.length - 1]?.rows ?? [])
  const chartCaption = groupBy ? 'rows of expanded groups' : `page ${pages?.length ?? 0}`
  const open =
    nested?.onRowOpen ?? (key ? (row: Row) => void navigate({ to: paths.detail(entity.id, String(row[key])) }) : undefined)
  const activeFilters = Object.keys(filters).length + (search.trim() ? 1 : 0) + (advanced ? 1 : 0)

  // Server actions run on the selected rows: only rows that are still loaded count (a refresh or new filter drops the rest).
  const bulk = !nested && (canBulkEdit(entity) || canBulkDelete(entity))
  const selectable = !!key && ((entity.actions?.length ?? 0) > 0 || !!nested?.selectable || bulk || controllerState.selectionAware)
  const loadedKeys = selectable ? data.rows.map((r) => String(r[key!])) : []
  const selectedRows = selectable ? data.rows.filter((r) => selection.keys.has(String(r[key!]))) : []
  const gridSelection = selectable
    ? {
        selected: new Set(selectedRows.map((r) => String(r[key!]))),
        loaded: loadedKeys.length,
        onToggle: (k: string, shift: boolean) =>
          setSelection((prev) => {
            const next = toggleSelection(prev.keys, loadedKeys, k, prev.anchor, shift)
            return { keys: next.selected, anchor: next.anchor }
          }),
        onToggleAll: () => setSelection((prev) => ({ keys: toggleAll(prev.keys, loadedKeys), anchor: null })),
      }
    : undefined

  const grid = (
    <GridTable
      entity={entity}
      table={table}
      columns={columns}
      items={data.items}
      density={density}
      filters={filters}
      onFilterChange={setFilter}
      groupBy={groupBy}
      groupAggregates={groupAggregates}
      onToggleGroup={(item) => data.toggleGroup(item.group.key)}
      onLoadMoreGroup={(item) => void data.loadGroupPage(item.group.key)}
      onEndReached={() => void data.flat.fetchNextPage()}
      hasMore={data.hasMore}
      loadingMore={data.flat.isFetchingNextPage}
      nextPageError={data.nextPageError}
      onRetryNextPage={data.retryNextPage}
      onRowOpen={open}
      selection={gridSelection}
      layout={layout}
      onLayoutChange={setLayout}
      totals={{ fns: totalFns, result: data.footer.data?.groups[0], loading: data.footer.isLoading, error: data.footer.error }}
      label={nested?.caption}
      emptyState={
        data.isLoading ? (
          <Text fz="sm" py="sm">
            {t('common.loadingEllipsis')}
          </Text>
        ) : (
          <Text fz="sm" py="sm">
            {activeFilters > 0 ? t('list.noRowsFiltered') : t('list.noRows')}
          </Text>
        )
      }
    />
  )

  const treeSwitch = treeCapable ? (
    <SegmentedControl
      size="xs"
      data-testid="keel-tree-mode"
      aria-label={t('tree.view')}
      value={treeMode ? 'tree' : 'list'}
      onChange={(v) => setTreeMode(v === 'tree')}
      data={[
        { value: 'tree', label: t('tree.asTree') },
        { value: 'list', label: t('tree.asList') },
      ]}
    />
  ) : null

  const clearSelection = () => setSelection({ keys: new Set(), anchor: null })
  useListControllers({ runtime: controllerRuntime, entity, viewId: view.id, nested: !!nested, selection: selectedRows, rowKey: (r) => String(r[key ?? '']), refresh })
  // Column chooser: every column in display order; moving swaps with the neighbour on the same side (frozen or not).
  const displayColumns = orderedColumns(columns, layout)
  const moveTarget = (id: string, delta: -1 | 1): string | undefined => {
    const index = displayColumns.findIndex((c) => c.id === id)
    const other = displayColumns[index + delta]
    return index >= 0 && other && pinSide(layout, other.id) === pinSide(layout, id) ? other.id : undefined
  }
  const onNew = nested ? nested.onNew : entity.key ? () => void navigate({ to: paths.create(entity.id) }) : undefined
  return (
    <ControllerScope runtime={controllerRuntime}>
      <Stack
        gap="xs"
        className={nested ? 'keel-list keel-list-nested' : 'keel-list'}
        data-entity={entity.id}
        data-collection={nested?.source.collection}
      >
        <ListToolbar
          entity={entity}
          columns={displayColumns.filter((c) => !(c.id in forcedHidden))}
          // Tree mode loads levels lazily (no flat pages): the badge shows the total of the (filtered) entity.
          loaded={treeMode || boards.board ? (data.total ?? 0) : data.rows.length}
          total={data.total}
          hasMore={treeMode || boards.board ? false : data.hasMore}
          search={searchInput}
          onSearch={canSearch(entity) ? setSearchInput : null}
          groupBy={groupBy}
          onGroupBy={setGroupBy}
          visibility={visibility}
          onToggleColumn={(id, visible) => setVisibility({ ...visibility, [id]: visible })}
          onMoveColumn={(id, delta) => {
            const target = moveTarget(id, delta)
            if (target) setLayout(dropColumn(layout, columns, id, target))
          }}
          canMoveColumn={(id, delta) => !!moveTarget(id, delta)}
          onResetLayout={() => setLayout(emptyLayout())}
          density={density}
          onDensity={setDensity}
          activeFilters={activeFilters}
          onClearFilters={() => {
            setFilters({})
            setAdvanced(null)
            setSearchInput('')
          }}
          advanced={{ value: advanced, onChange: setAdvanced }}
          objectSets={variantsEnabled ? <ObjectSetMenu entity={entity} advanced={advanced} onAdvanced={setAdvanced} filter={filter} /> : null}
          aiFilter={!nested}
          slot={<>{nested ? null : <Slot name="listView.toolbar" entity={entity} />}<ClientActions target="toolbar" targets={selectedRows} /></>}
          variants={
            variantsEnabled && variants.isSuccess ? (
              <VariantMenu
                viewId={view.id}
                variants={variants.data}
                current={variant ? (variants.data.find((v) => v.id === variant.id) ?? variant) : null}
                onApply={applyVariant}
                capture={() => captureState({ sorting, visibility, filters, search: searchInput, groupBy, layout, advanced }, columns, filter)}
                scheduleDraft={canExport(entity) ? () => scheduleExport(entity, exportRequest(columns, visibility, filter, sort), variant?.name) : undefined}
              />
            ) : null
          }
          export={!nested && canExport(entity) ? <ExportMenu entity={entity} label={variant?.name} request={() => exportRequest(columns, visibility, filter, sort)} /> : null}
          import={!nested && canImport(entity) ? <ImportButton entity={entity} /> : null}
          bulk={
            bulk ? (
              <BulkActions
                entity={entity}
                selectedIds={selectedRows.map((r) => String(r[key!]))}
                filter={filter}
                total={data.total}
                onDone={clearSelection}
              />
            ) : null
          }
          heading={nested ? { text: nested.caption, order: 2 } : undefined}
          tree={boards.switcher ? <>{treeSwitch}{boards.switcher}</> : treeSwitch}
          actions={
            <ActionBar
              entity={entity}
              context="list"
              onNew={onNew}
              onRefresh={refresh}
              selection={selectedRows}
              onActionDone={clearSelection}
              onActionError={nested?.onActionError}
              extra={nested?.renderActions?.(selectedRows, clearSelection)}
            />
          }
        />
        {telemetry && chartsOf(entity).length > 0 ? (
          <SegmentedControl size="xs" w="fit-content" aria-label={t('trend.mode')} data-testid="keel-trend-mode"
            data={[{ value: 'rows', label: t('trend.modeRows') }, { value: 'trend', label: t('trend.modeTrend') }]}
            value={showTrend ? 'trend' : 'rows'} onChange={(v) => setTrendMode(v === 'trend')} />
        ) : null}
        {showTrend ? <TrendView entity={entity} filter={filter} /> : null}
        {telemetry && !showTrend ? (
          <>
            <TimeRangePicker value={time} onChange={setTime} />
            <Grid gap="xs">
              <Grid.Col span={{ base: 12, lg: 8 }}>
                <TelemetryChart entity={entity} rows={chartRows} caption={chartCaption} />
              </Grid.Col>
              <Grid.Col span={{ base: 12, lg: 4 }}>
                <TelemetryStats entity={entity} filter={filter} range={time.range} />
              </Grid.Col>
            </Grid>
          </>
        ) : null}
        {data.error && !showTree && !showTrend ? <ProblemAlert error={data.error} onRetry={refresh} /> : null}
        {treeCapable && treeMode && !showTree ? (
          <Text fz="xs" c="dimmed" data-testid="keel-tree-flat-note">
            {t('tree.flatWhenFiltered')}
          </Text>
        ) : null}
        {showTrend ? null : boards.board ? (
          <KanbanBoard entity={entity} board={boards.board} filter={filter} sort={sort} onOpen={open} />
        ) : (
          // Latest-value columns of time series read the rendered rows' values in one batch (see LatestValuesProvider).
          <LatestValuesProvider entity={entity}>
            {showTree ? (
              <TreeTable entity={entity} columns={orderedColumns(visibleColumns, layout)} sort={sort} density={density} onRowOpen={open} layout={layout} />
            ) : grid}
          </LatestValuesProvider>
        )}
      </Stack>
    </ControllerScope>
  )
}
