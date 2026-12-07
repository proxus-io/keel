// @keel/react — model-driven React runtime for Keel (metadata in, screens out).
export * from './api/types'
export * from './api/trendTypes'
export { KeelClient, KeelApiError, errorMessage, sessionMetaCache, ifMatch, rawBody } from './api/client'
export type { KeelClientOptions, MetaCache, TokenGetter, CreateResult } from './api/client'
export { crit, criteriaFields } from './api/criteria'
export { evaluate, matches } from './api/evaluate'
export type { EvaluationContext } from './api/evaluate'
export { resolveLayerCaption, withLayerCaption, MAX_CAPTION_LOCALES, type LayerCaption } from './api/layerCaptions'
export { appearanceFor, itemEffect, appearanceColor, appearanceStyle } from './views/appearance'
export type { AppearanceEffect, AppearanceResult } from './views/appearance'
export {
  keelKeys,
  useMeta,
  useEntityMeta,
  useInfiniteRows,
  useGroups,
  useObject,
  useLookup,
  useCreateObject,
  usePatchObject,
  useDeleteObject,
  useNewObject,
  useRunAction,
  invalidateEntity,
  invalidateOwned,
  invalidateAfterWrite,
  useLinkCollection,
  fetchRows,
  fetchGroups,
  versionOf,
  useVariants,
  useSaveVariant,
  useDeleteVariant,
} from './api/hooks'
export type { PatchVariables, DeleteVariables, RunActionVariables, LinkVariables, SaveVariantInput } from './api/hooks'
export * from './actions/actions'
export { KeelProvider, useKeel, createKeelQueryClient } from './context'
export type { KeelProviderProps, KeelContextValue, KeelUser } from './context'
export * from './model'
export * from './format'
export { currencyOf, currentDefaultCurrency, isCurrencyCode, setDefaultCurrency } from './money'
export { currentUnitSystem, displayQuantity, setUnitSystem, toImperial, unitLabel, type UnitSystem } from './unitConversion'
export { KeelRegistry, registerViewOverrides, viewIdFromPath } from './registry/registry'
export type {
  EditorProps,
  EditorComponent,
  EditorKey,
  ViewKind,
  ListViewProps,
  NestedListOptions,
  DetailViewProps,
  DetailExtraContext,
  ViewOverride,
  SlotName,
  SlotProps,
  OverrideModules,
  CellProps,
  CellComponent,
  CellKey,
} from './registry/registry'
export { createDefaultRegistry } from './registry/defaults'
export { ControllerRuntime, clientActionReason } from './controllers/runtime'
export type { ControllerHost, CancelOutcome } from './controllers/runtime'
export { matchesTarget, mergeMemberStates, mergeActionStates, restrictEffect, effectiveField } from './controllers/match'
export { useControllerScope, useControllerSnapshot } from './controllers/ControllerScope'
export { StandardActionIds } from './views/common/ActionBar'
export type {
  ControllerViewKind,
  ControllerViewInfo,
  ControllerTarget,
  MemberState,
  ActionState,
  ClientActionDef,
  ClientActionTarget,
  NotifyOptions,
  ConfirmOptions,
  ControllerContext,
  CancelableEvent,
  ObjectChange,
  SavingEvent,
  SavedEvent,
  ControllerActionInfo,
  ActionExecutingEvent,
  ActionExecutedEvent,
  ViewController,
  ControllerDefinition,
  ControllerSnapshot,
} from './controllers/types'
export * from './editors/basic'
export { RadioChoiceEditor, SegmentedChoiceEditor, choiceOptions, choiceKey, choiceValue } from './editors/choice'
export type { ChoiceOption } from './editors/choice'
export { ColorEditor, PasswordEditor, RatingEditor } from './editors/extra'
export { datePattern, timePattern, parseDateText, numberInputFormat, numberStep, numberFormatSpec } from './editors/localeFormats'
export { normalizeDigits } from './editors/localeFormats'
export { foldText, foldContains, foldStartsWith, foldEndsWith, compareCodePoints } from './api/keelText'
export { LookupEditor, LookupSelect } from './editors/LookupEditor'
export { FileEditor, useFileField } from './editors/FileEditor'
export { ImageEditor } from './editors/ImageEditor'
export { checkFile, formatBytes, acceptAttribute } from './editors/files'
export type { LookupSelectProps } from './editors/LookupEditor'
export { LookupPopup, type LookupPopupProps } from './editors/lookup/LookupPopup'
export { QuickCreateDialog, type QuickCreateDialogProps } from './editors/lookup/QuickCreateDialog'
export type { LookupSource } from './editors/lookup/lookupData'
export { AdvancedFilterButton, AdvancedFilterChip } from './views/list/filterBuilder/AdvancedFilter'
export {
  compileFilter,
  filterFields,
  MAX_RELATION_DEPTH,
  operatorsFor,
  type FilterCondition,
  type FilterGroup,
  type FilterNode,
  type FilterOp,
  type FilterRelation,
  type FilterScope,
  type FilterSet,
  newSet,
} from './views/list/filterBuilder/filterTree'
export { filterScope, useFilterScope } from './views/list/filterBuilder/filterScope'
export * from './schema/formValues'
export * from './schema/collections'
export { entityFormSchema, memberSchema, decimalPlaces, messages as validationMessages } from './schema/metaZod'
export * from './views/list/filterModel'
export { ListView, PAGE_SIZE } from './views/list/ListView'
export { KanbanBoard, type KanbanBoardProps } from './views/kanban/KanbanBoard'
export { useBoardChoice } from './views/kanban/BoardSwitch'
export {
  boardsOf, canMove, cardColumns, columnCounts, columnRequest, resolveBoard, transitionFor, wipState,
  type Board, type KanbanColumn, type MoveMode,
} from './views/kanban/kanbanModel'
export { GridTable, rowHeights } from './views/list/GridTable'
export type { Density } from './views/list/GridTable'
export { DetailView } from './views/detail/DetailView'
export { CollectionTabs, CollectionPanel } from './views/detail/CollectionTabs'
export type { CollectionTabsProps, CollectionPanelProps } from './views/detail/CollectionTabs'
export { LayoutRenderer } from './views/detail/LayoutRenderer'
export type { LayoutRendererProps } from './views/detail/LayoutRenderer'
export { VariantMenu } from './views/list/VariantMenu'
export type { VariantMenuProps } from './views/list/VariantMenu'
export { applyState, captureState } from './views/list/variants'
export { BooleanCell, EnumBadgeCell, ProgressCell, ReferenceCell, UserCell, enumBadgeCell } from './views/list/cells'
export { CellValue } from './views/list/columns'
export {
  allowedAggregates,
  clampWidth,
  effectiveTotals,
  emptyLayout,
  mergeOrder,
  orderedColumns,
  pinOffsets,
  MAX_TOTALS,
  MAX_WIDTH,
  MIN_WIDTH,
} from './views/list/gridLayout'
export type { GridLayout, PinSide } from './views/list/gridLayout'
export type { ListState } from './views/list/variants'
export { AggregatedGrid } from './views/detail/AggregatedGrid'
export type { AggregatedGridProps, LinesFormValues } from './views/detail/AggregatedGrid'
export { LinkDialog } from './views/detail/LinkDialog'
export type { LinkDialogProps } from './views/detail/LinkDialog'
export { useAggregated, LINES_REQUEST } from './views/detail/useAggregated'
export type { AggregatedPart, DetailFormValues } from './views/detail/useAggregated'
export { ActionBar } from './views/common/ActionBar'
export { ServerActions } from './views/common/ServerActions'
export type { ServerActionsProps } from './views/common/ServerActions'
export { StateBadge, StateMenu } from './views/common/StateMenu'
export type { StateMenuProps } from './views/common/StateMenu'
export type { ActionBarProps } from './views/common/ActionBar'
export { Slot } from './views/common/Slot'
export { ProblemAlert, ViewProblem } from './views/common/ProblemAlert'
export { TelemetryChart } from './views/telemetry/TelemetryChart'
export { TelemetryStats } from './views/telemetry/TelemetryStats'
export { TimeRangePicker } from './views/telemetry/TimeRangePicker'
export { presetRange, refreshedRange, timeRangePresets } from './views/telemetry/timeRange'
export { TrendView, type TrendViewProps } from './views/trend/TrendView'
export { TrendChart, type TrendChartProps } from './views/trend/TrendChart'
export { TrendPanel, scopedCharts } from './views/trend/TrendPanel'
export { DashboardView, DashboardPage } from './views/dashboard/DashboardView'
export { DashboardNavigation, KeelStartPage, orderedDashboards } from './views/dashboard/DashboardNavigation'
export { SafeMarkdown } from './views/dashboard/SafeMarkdown'
export { parseMarkdown, safeHref } from './views/dashboard/markdown'
export { kpiRequests, chartPoints, changeOf, startPageChoice, dashboardOfChoice } from './views/dashboard/dashboardModel'
export { AttachmentsPanel } from './views/attachments/AttachmentsPanel'
export { AttachmentPreview } from './views/attachments/AttachmentPreview'
export { useAttachments, attachmentsKey } from './views/attachments/useAttachments'
export { previewKind, fileKind, checkAttachment, planUploads } from './views/attachments/attachmentsModel'
export { listAttachments, uploadAttachment, attachmentBlob, deleteAttachment } from './api/attachmentsApi'
export type * from './api/dashboardTypes'
export { useSeries, type SeriesBase, type SeriesSource } from './views/trend/useSeries'
export {
  TREND_PRESETS, chartSpecs, chartsOf, fallbackChart, initialPreset, panWindow, presetWindow, shapeTrend, trendCsv, zoomWindow,
  type TrendData, type TrendLine, type TrendRow, type TrendWindow,
} from './views/trend/trendModel'
export { AlarmBell } from './alarms/AlarmBell'
export { AlarmConsole, AlarmTable, consoleFilter } from './alarms/AlarmConsole'
export { AlarmDetailPane } from './alarms/AlarmDetailPane'
export { AlarmsPanel } from './alarms/AlarmsPanel'
export { AlarmToasts, ALARM_TOASTS_SETTING } from './alarms/AlarmToasts'
export { AlarmCommandModal, SeverityBadge as AlarmSeverityBadge, StateBadge as AlarmStateBadge, scopeLabel as alarmScopeLabel, type CommandDialog as AlarmCommandDialog } from './alarms/AlarmBits'
export { subscribeAlarms, publishAlarm } from './alarms/alarmBus'
export {
  alarmKeys, useAlarmCommand, useAlarmDetail, useAlarmList, useAlarmsMeta, useAlarmSummary, useMarkAlarmsSeen, type AlarmCommand,
} from './alarms/alarmHooks'
export * from './alarms/alarmModel'
export type * from './api/importTypes'
export { ImportApi } from './api/importApi'
export type { ImportSend, ImportApiHelpers } from './api/importApi'
export { ImportButton, canImport } from './views/import/ImportButton'
export type { ImportButtonProps } from './views/import/ImportButton'
export { ImportWizard } from './views/import/ImportWizard'
export type { ImportWizardProps } from './views/import/ImportWizard'
export * as importModel from './views/import/importModel'
export type * from './api/bulkTypes'
export { BulkActions } from './views/bulk/BulkActions'
export type { BulkActionsProps } from './views/bulk/BulkActions'
export { BulkEditDialog } from './views/bulk/BulkEditDialog'
export type { BulkEditDialogProps } from './views/bulk/BulkEditDialog'
export { BulkResultView } from './views/bulk/BulkResultView'
export * as bulkModel from './views/bulk/bulkModel'
export { KeelShell, KeelNavigation, ColorSchemeToggle, ThemeSwitch, SettingsButton } from './shell/KeelShell'
export { CommandPalette, CommandPaletteButton, openCommandPalette } from './shell/palette/CommandPalette'
export { AppActionsMenu } from './shell/appActions/AppActionsMenu'
export { appActionCommands, appActionsOf, requestAppAction, type AppActionRequest } from './shell/appActions/appActionCommands'
export {
  registerPaletteCommands, builtInCommands, pushRecent, parseRecent, recordOfPath,
  type PaletteCommand, type PaletteCommandSource, type PaletteContext, type RecentRecord,
} from './shell/palette/paletteCommands'
export { LocaleMenu } from './shell/LocaleMenu'
export * from './i18n'
export { ZonedDateTimePicker, formatWallPattern, dateTimePattern, type ZonedDateTimePickerProps } from './editors/ZonedDateTimePicker'
export { createKeelRoutes, EntityListView, EntityDetailView } from './shell/routes'
export { paths } from './shell/paths'
export { ViewAsBanner } from './shell/ViewAsBanner'
export { SecurityPage } from './admin/SecurityPage'
export { MatrixTable } from './admin/MatrixTable'
export type { MatrixTableProps } from './admin/MatrixTable'
export { ExplainPanel } from './admin/ExplainPanel'
export type { ExplainPanelProps } from './admin/ExplainPanel'
export { ExplainResult } from './admin/ExplainResult'
export { ViewAsDialog } from './admin/ViewAsDialog'
export type { ViewAsDialogProps } from './admin/ViewAsDialog'
export { WhyLink } from './admin/WhyLink'
export {
  cellStyle,
  cellRoles,
  cellIndex,
  matrixColumns,
  matrixOperations,
  explainOperations,
  requestFromCell,
  buildExplainRequest,
  parseSecuritySearch,
} from './admin/explain'
export { viewAsSession, viewAsToken, setViewAsSession, setViewAsScope, subscribeViewAs, viewAsIdentity, readOnlyMeta } from './api/viewAs'
export { parseSse } from './api/sse'
export type { SseMessage } from './api/sse'
export { connectLive, backoffDelay, parseChange, parseHello } from './live/connect'
export type { LiveChange, LiveEvent, LiveStatus, ConnectLiveOptions } from './live/connect'
export { planInvalidation, applyInvalidation, cachedVersionOf } from './live/invalidate'
export type { InvalidationPlan } from './live/invalidate'
export { registerEditing, dirtyEditors, isEditingDirty } from './live/editing'
export type { LiveEditor } from './live/editing'
export { LiveUpdates, useLiveStatus, LIVE_DEBOUNCE_MS } from './live/LiveUpdates'
export { LiveIndicator } from './live/LiveIndicator'
export { subscribeTelemetry, useTelemetryStream, telemetryStreams, TelemetryStreams, parseTelemetryFrame, parseTelemetryGap, TELEMETRY_UNAVAILABLE } from './live/telemetry'
export type { TelemetryEvent, TelemetryFrame, TelemetryGap, TelemetrySubscribeOptions } from './live/telemetry'
export { RemoteChangeBanner } from './views/detail/RemoteChangeBanner'
export type { RemoteChangeBannerProps } from './views/detail/RemoteChangeBanner'
export * from './theme/color'
export * from './theme/spec'
export * from './theme/presets'
export { BRAND_COLOR, keelThemeOverride, keelCssVariables, specVars, createKeelTheme, fullTheme } from './theme/createKeelTheme'
export { THEME_ATTRIBUTE, scopedPresetCss, acquirePresetStylesheet, usePresetStylesheet } from './theme/presetStyles'
export * as fluentTokens from './theme/fluent/tokens'
export { fluentTier } from './theme/fluent/components'
export type { ResolvedKeelTheme } from './theme/createKeelTheme'
export { KeelThemeProvider, useKeelTheme, effectivePreset } from './theme/KeelThemeProvider'
export type { KeelThemeProviderProps, KeelThemeContextValue, KeelThemeBranding } from './theme/KeelThemeProvider'
export { ThemeMenu, presetLabel } from './theme/ThemeMenu'
export { ThemePreview, scopedThemeVariables } from './theme/ThemePreview'
export type { ThemePreviewProps } from './theme/ThemePreview'
export * from './branding/branding'
export { BrandingSync, KeelBrand, useBrandingImage } from './branding/BrandingSync'
export { BrandingImages, isBrandingImageFile } from './branding/BrandingImages'
export { BrandingPage } from './branding/BrandingPage'
export * from './settings/settings'
export { KeelSettingsProvider, useSettingsController, useUiSettings, settingsKey } from './settings/SettingsProvider'
export type { KeelSettingsOptions, KeelSettingsController } from './settings/SettingsProvider'
export { useColorSchemeChoice } from './settings/SettingsSync'
export { SettingsPage } from './settings/SettingsPage'
export { SettingControl, settingLabel, choiceLabel } from './settings/SettingControl'
export { KeelViewArea, useCurrentViewTarget } from './shell/views/ViewArea'
export { TabsArea } from './shell/views/TabsArea'
export type { TabsAreaProps } from './shell/views/TabsArea'
export { TabStrip } from './shell/views/TabStrip'
export { MasterDetail, SplitPane, TargetView } from './shell/views/ViewRenderer'
export type { MasterDetailProps } from './shell/views/ViewRenderer'
export * from './shell/views/tabsModel'
export * from './shell/views/viewTarget'
export { ViewHostProvider, useViewHost, useViewSearch } from './shell/views/ViewHost'
export type { ViewGuard, NextLocation, ViewHostValue } from './shell/views/ViewHost'
export { UnsavedChangesDialog } from './views/detail/UnsavedChangesDialog'
export type { UnsavedChangesDialogProps } from './views/detail/UnsavedChangesDialog'
export * from './api/usersTypes'
export { usersApi, usersQueryString, withReason, MAX_LOOKUP_IDS } from './api/usersApi'
export type { UsersApi } from './api/usersApi'
export * from './users/users'
export {
  usersKeys, useMe, useUsers, useUser, useUserHistory, useUserMutations, useUserRef, useUserSearch, useTenants, useTenantMutation,
  userBatcher, useUsersIdentity,
} from './users/hooks'
export { UsersPage, RoleBadges } from './users/UsersPage'
export { UserDetailPage } from './users/UserDetailPage'
export { UserHistory } from './users/UserHistory'
export { AccountPage } from './users/AccountPage'
export { TenantsPage } from './users/TenantsPage'
export { UserEditor } from './users/UserEditor'
export { UserName } from './users/UserName'
export { UsersNavigation, AccountButton } from './users/UsersNav'
export { RelationsPanel } from './views/graph/RelationsPanel'
export { GraphExplorer } from './views/graph/GraphExplorer'
export * from './api/objectSetsApi'
export * from './objectSets/objectSetModel'
export { ObjectSetsPage } from './objectSets/ObjectSetsPage'
export { ObjectSetMenu, type ObjectSetMenuProps } from './objectSets/ObjectSetMenu'
export { ObjectSetEditDialog } from './objectSets/ObjectSetEditDialog'
// Scheduled reports, subscriptions and notifications (`/api/schedules`, `/api/notifications`).
export * from './api/schedulesApi'
export * from './api/schedulesTypes'
export * from './schedules/scheduleModel'
export { openScheduleDialog, closeScheduleDialog } from './schedules/scheduleBus'
export { ScheduleDialogHost } from './schedules/ScheduleDialog'
export { SchedulesPage, ScheduleTable } from './schedules/SchedulesPage'
export { NotificationBell } from './schedules/NotificationBell'
export { ScheduleMenuItem } from './schedules/ScheduleMenuItem'
export { ScheduleButton } from './schedules/ScheduleButton'
export { GraphCanvas, type GraphCanvasProps } from './views/graph/GraphCanvas'
export { graphKeys, useNeighbors } from './views/graph/graphHooks'
export * from './views/graph/graphModel'
export * from './api/graphTypes'
export * from './api/seriesTypes'
export { SeriesPanel } from './views/series/SeriesPanel'
export { Sparkline, type SparklineProps } from './views/series/Sparkline'
export { seriesKeys, useLatestBadges, useLatestSeries, useObjectSeriesSource, useSeriesOverview, type LatestBadge } from './views/series/seriesHooks'
export * from './views/series/seriesModel'
export { LatestValuesProvider, SeriesCell } from './views/series/LatestValues'
export { chunkIds, createLatestHub, latestByObject, latestCellState, type LatestCellState, type LatestHub, type LatestWanted } from './views/series/latestColumns'
// Business time zones and work calendars: zone switch, business-time line, calendar editor and page.
export * from './api/calendarTypes'
export * from './api/calendarsApi'
export * from './calendar/calendarModel'
export * from './calendar/siteTime'
export { BusinessTimeLine } from './calendar/BusinessTimeLine'
export { CalendarEditorDialog, type CalendarEditorDialogProps } from './calendar/CalendarEditorDialog'
export { CalendarsPage, CalendarBadge, shiftsText } from './calendar/CalendarsPage'
export { WorkCalendarPanel } from './calendar/WorkCalendarPanel'
export { TimeZoneEditor, WorkCalendarEditor } from './editors/BusinessEditors'
export * from './views/trend/zoneMode'
export { ZoneModeSwitch, ZoneSuffix } from './views/trend/ZoneModeSwitch'
// Runtime dashboards — viewer and widget library (dash-view): canvas, viewer / kiosk pages, widget registry and built-in widgets.
export { DashboardCanvas, type DashboardCanvasProps } from './dashboards/view/DashboardCanvas'
export { RuntimeDashboardPage, KioskDashboardPage, DashboardViewer, type RuntimeDashboardPageProps } from './dashboards/view/RuntimeDashboardPage'
export { registerWidget, getWidget, listWidgets, type WidgetDefinition, type WidgetRenderProps } from './dashboards/registry'
import { registerBuiltinWidgets } from './dashboards/widgets'
export { registerBuiltinWidgets, builtinWidgetTypes } from './dashboards/widgets'
export { WIDGET_DEFAULTS, optionsOf, type WidgetOptionsMap } from './dashboards/widgets/widgetOptions'
export { withDataStates, WidgetSkeleton, WidgetEmpty, WidgetError, WidgetForbidden, dataStateOf } from './dashboards/widgets/WidgetState'
export { setRuntimeDashboardPath, runtimeDashboardPath } from './dashboards/widgets/links'
export { useDashboardRecord, fetchDashboardRecord, postDashboardQuery, dashboardViewKeys } from './dashboards/data/api'
export { createQueryBatcher, type QueryBatcher } from './dashboards/data/batcher'
export { DashboardRuntimeContext, useDashboardRuntime, type DashboardRuntime } from './dashboards/data/runtime'
export type { CrossFilter } from './dashboards/data/requests'
export { formatDisplay, displayText, type DisplayValue } from './dashboards/format/display'
export { formatQuantity, quantityText } from './dashboards/format/units'
export { resolveFieldConfig, thresholdStep, findMapping } from './dashboards/format/fieldConfig'
export { themeColor } from './dashboards/format/colors'
// Runtime dashboard builder (dash-build): REST hooks, list page, builder, routes, navigation and the pure document model.
export * from './dashboards/api/dashboardsApi'
export { useDashboards, useDashboard, useDashboardVersions, useDashboardVersion, useDashboardMutation, useDashboardQuery, type DashboardMutation } from './dashboards/api/hooks'
export { dashPaths } from './dashboards/builder/dashPaths'
export { DashboardsListPage, RuntimeDashboardRoute, DashboardEditRoute, NewDashboardRoute } from './dashboards/builder/DashboardRoutes'
export { DashboardBuilderPage, NewDashboardPage } from './dashboards/builder/DashboardBuilderPage'
export { RuntimeDashboardsNavigation } from './dashboards/builder/RuntimeDashboardsNavigation'
export { widgetCatalog, suggestWidgets, type CatalogEntry, type PickerSource } from './dashboards/builder/model/catalog'
export { buildTemplate, TEMPLATE_IDS, type TemplateId } from './dashboards/builder/model/templates'
export { validateDoc, parseDoc, type DocProblem, type DocValidation } from './dashboards/builder/model/validate'
export { localText, setLocalText } from './dashboards/builder/model/localText'
// The built-in widgets are registered with the package (builder pickers and previews read the registry).
registerBuiltinWidgets()
