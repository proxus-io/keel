// Wire types of the Keel HTTP API (see Keel.AspNetCore MetaWriter / ResultJsonWriter and Keel.Runtime CriteriaJson).
import type { AggregateSpec, Criteria, Scalar, SortSpec } from './criteriaTypes'
import type { AttachmentsMeta, DashboardMeta } from './dashboardTypes'
import type { BusinessZoneMeta, ZoneMode } from './calendarTypes'

export type DataType =
  | 'string'
  | 'int32'
  | 'int64'
  | 'decimal'
  | 'double'
  | 'boolean'
  | 'guid'
  | 'dateTime'
  | 'date'
  | 'enum'
  | 'json'

export interface EnumValueMeta {
  name: string
  value: number
  caption: string
}

/** One member of an entity as trimmed by /api/meta for the caller's role set. */
export interface MemberMeta {
  id: string
  name: string
  dataType: DataType
  caption: string
  order: number
  required: boolean
  nullable: boolean
  isKey?: boolean
  readOnly?: boolean
  hidden?: boolean
  maxLength?: number
  precision?: number
  scale?: number
  rangeMin?: number
  rangeMax?: number
  filterable: boolean
  sortable: boolean
  groupable: boolean
  enumValues?: EnumValueMeta[]
  /** Target entity id; present only when the target entity is readable. */
  reference?: string
  /** Display path of a reference, e.g. "Category.Name"; present only when the target display member is readable. */
  lookupPath?: string
  /**
   * `[Reference(DataSourceCriteria)]`: candidates come from KeelClient.candidates (computed and enforced by the server); a change of a
   * `dependsOn` member (of the same object) may invalidate the value, so forms clear it.
   */
  dataSource?: { dependsOn: string[] }
  editorAlias?: string
  canRead: boolean
  canWrite: boolean
  canCreate: boolean
  /** Calculated member (computed on the server, never stored): read-only, not in list views or queries. */
  calculated?: boolean
  dependsOn?: string[]
  /** `[Sensitive]`: never exported, hidden in the audit trail. */
  sensitive?: boolean
  unit?: string // `[Member(Unit = "°C")]`: shown next to values in trend charts
  /** `[Member(Format = ..)]` of numeric members: `percent` (25 = 25 %), `currency:XXX` (ISO 4217) or `currency` (the row's currency,
   * else the organization's `money.currency`); absent = plain number. */
  format?: string
  /** `[Currency(nameof(Code))]`: the member holding each row's ISO 4217 code. */
  currencyMember?: string
  /** `[Member(ConvertUnits = true)]`: shown converted to imperial units when the user chose them (`ui.unitSystem`). */
  convertUnits?: boolean
  /** Unit semantics (`[Member(QuantityKind, UnitIri, Ucum)]`). */
  quantity?: { kind?: string; unit?: string; ucum?: string }
  /** `[File]` member: the value is a file id (upload with KeelClient.uploadFile, download with fileBlob). */
  file?: FileMemberMeta
  /** The state member of this state machine (id in `EntityMeta.stateMachines`): it changes through transitions only (canWrite false). */
  stateMachine?: string
  /** `[AutoNumber]`: the server assigns the value in the commit (readOnly; canWrite / canCreate false). */
  autoNumber?: AutoNumberMeta
  /** A bulk edit may set this member (writable, not key / read-only / state / auto-numbered / file / json). */
  bulkEdit?: boolean
  /** `[TimeZone]` string member (IANA id; editor alias `timeZone`) / `[WorkCalendar]` string member (a calendar name; `workCalendar`). */
  timeZone?: boolean
  workCalendar?: boolean
}

/** Numbering of an `[AutoNumber]` member. */
export interface AutoNumberMeta {
  /** Format of string members, e.g. `PO-{yyyy}-{0000}` (absent for integer counters). */
  pattern?: string
  when: 'onCreate' | 'onTransition'
  /** The transition that assigns the number (`when: 'onTransition'`). */
  transition?: string
}

/** Upload rules of a `[File]` member (the server enforces them; the UI checks them before uploading). */
export interface FileMemberMeta {
  /** Declared size limit in bytes (absent: the host default applies). */
  maxBytes?: number
  /** Accepted content types (`image/png`) and extensions (`.dxf`); empty = any file. */
  accept: string[]
  /** Raster images only (PNG, JPEG, GIF, WebP): previewed inline. */
  image: boolean
}

/** Metadata of a stored file (`$files` of GET objects, minus the id). */
export interface FileInfo {
  fileName: string
  contentType: string
  size: number
}

/** POST /files: a pending upload; save `id` in the member to attach it. */
export interface UploadedFile extends FileInfo {
  id: string
  sha256: string
}

/** A member of an action's parameters object (popup form). */
export interface ParameterMemberMeta extends MemberMeta {
  /** The parameters class's initializer value. */
  default?: unknown
}

export interface ActionChoiceMeta {
  value: string
  caption: string
}

/** A server action the caller may run (trimmed by /api/meta). */
export interface ActionMeta {
  id: string
  name: string
  caption: string
  selection: 'none' | 'single' | 'multiple'
  kind: 'simple' | 'popup' | 'singleChoice'
  requiredOperation: 'read' | 'write'
  confirmation?: string
  category?: string
  /** Translated category caption (menu label); `category` stays the stable key. */
  categoryCaption?: string
  icon?: string
  order: number
  choices?: ActionChoiceMeta[]
  parameters?: { id: string; caption: string; members: ParameterMemberMeta[] }
  /** A state machine transition (shown in the state menu, not the toolbar). Guards are evaluated by the server (`$actions`). */
  transition?: TransitionMeta
}

/** The transition of a state machine action: source states, target state (enum names) and whether a reason is required. */
export interface TransitionMeta {
  machine: string
  from: string[]
  to: string
  requireReason: boolean
}

/** A state of a state machine (enum name, translated caption, UI color). */
export interface StateMeta {
  /** Enum name (criteria, transition from / to). */
  value: string
  /** Enum value (objects and rows carry the state member as this number). */
  number: number
  caption: string
  color?: string
  final: boolean
}

/** A state machine of an entity (listed when its state member is readable). */
export interface StateMachineMeta {
  id: string
  name: string
  member: string
  initial: string
  states: StateMeta[]
}

/** Body of POST /api/actions/{actionId}. */
export interface ActionRequest {
  ids: string[]
  parameters?: Record<string, unknown>
  /** Audit reason (at most 500 characters); required by transitions with `requireReason`. */
  reason?: string
}

/** Result of POST /api/actions/{actionId}. */
export interface ActionResult {
  message: string | null
  refresh: boolean
  affected: number
  navigateTo: { entityId: string; id: string } | null
}

export interface EntityOperations {
  read: boolean
  write: boolean
  create: boolean
  delete: boolean
  navigate: boolean
  /** Audited entities only: the caller may read object histories (absent: not audited or older server). */
  history?: boolean
  /** The caller may export rows (CSV / XLSX). */
  export?: boolean
  /** The caller may import rows (CSV / XLSX with preview). */
  import?: boolean
  /** The caller may change several selected rows at once (bulk edit; rows are still checked one by one). */
  bulkEdit?: boolean
  /** The caller may delete several selected rows at once. */
  bulkDelete?: boolean
}

export interface EntityMeta {
  id: string
  name: string
  module: string
  caption: string
  kind: 'entity' | 'telemetry'
  key: string | null
  display: string | null
  navigationGroup: string
  /** Telemetry only: the mandatory time member. */
  time?: string
  /** Telemetry only: storage ORDER BY members. */
  orderBy?: string[]
  operations: EntityOperations
  members: MemberMeta[]
  listView: ListViewMeta
  detailView: DetailViewMeta
  /** Lookup (reference picker) columns (absent on older servers). */
  lookupView?: { id: string; columns: string[] }
  /** Named views (`?view=<id>`), trimmed like the default ones. */
  views?: ViewMeta[]
  /** Conditional Appearance rules (UI only, never security), trimmed for the caller. */
  appearance?: AppearanceRuleMeta[]
  /** Server actions the caller may run (absent on older servers). */
  actions?: ActionMeta[]
  /** Collections whose element entity the caller may read, sorted by order (absent on older servers). */
  collections?: CollectionMeta[]
  /** State machines whose state member the caller may read. */
  stateMachines?: StateMachineMeta[]
  /** Knowledge-graph relation ends the caller may traverse from this entity (absent when none). */
  relations?: import('./graphTypes').RelationMeta[]
  /** Tree entities (`[Hierarchy]`): the parent reference member and the depth limit; absent otherwise or when the parent is unreadable. */
  hierarchy?: HierarchyMeta
  trendCharts?: import('./trendTypes').TrendChartMeta[] // telemetry: `[TrendChart]` defaults, trimmed for the caller
  series?: import('./seriesTypes').SeriesMeta[] // `[TimeSeries]` / `[TimeSeriesRollup]` the caller may read
  /** `[Kanban]` boards whose grouping member the caller may read (card members trimmed). */
  kanbans?: KanbanMeta[]
  /** `[Attachments]` entities whose attachments the caller may see. */
  attachments?: AttachmentsMeta
  /** Where each row's business (plant) zone comes from; absent when none or not readable by the caller (the tenant zone applies). */
  businessZone?: BusinessZoneMeta
}

/** A Kanban board: one column per value of the enum `member`, in enum order. */
export interface KanbanMeta {
  /** Board id within the entity (`?board=<name>`). */
  name: string
  caption: string
  /** The grouping enum member (a state member moves through transitions, any other enum by a save). */
  member: string
  /** Readable members shown on the cards below the display member. */
  cardMembers: string[]
  /** Work-in-progress limits per enum value name (a signal: moves are not blocked). */
  wipLimits: Record<string, number>
  /** The list opens as this board until the user picks another view. */
  default: boolean
}

export interface HierarchyMeta {
  parent: string
  maxDepth: number
}

/** A node of a detail layout (see Keel.AspNetCore MetaViewWriter). Items carry the member id, collections the collection id. */
export interface LayoutNodeMeta {
  type: 'root' | 'group' | 'tabs' | 'tab' | 'item' | 'collection' | 'space' | 'panel'
  id: string
  /** Panels: the registered panel name (`history` for the audit trail). */
  panel?: string
  caption?: string
  showCaption?: boolean
  columns?: number
  span?: number
  member?: string
  collection?: string
  display?: 'inline' | 'list'
  editorAlias?: string
  readOnly?: boolean
  children?: LayoutNodeMeta[]
}

/** A list view: trimmed column paths in order plus view defaults. */
export interface ListViewMeta {
  id: string
  columns: string[]
  hiddenColumns?: string[]
  widths?: Record<string, number>
  captions?: Record<string, string>
  /** Default footer totals by column path (`[ListBuilder.Column(summary:)]`); users change them in their variants. */
  summaries?: Record<string, AggregateSpec['fn']>
  sort?: SortSpec[]
  groupBy?: string
  caption?: string
}

/** A detail view: member ids flattened from the layout, and the layout tree (absent on older servers and synthetic views). */
export interface DetailViewMeta {
  id: string
  items: string[]
  layout?: LayoutNodeMeta
  caption?: string
}

export type ViewMeta = (ListViewMeta & { kind: 'list'; name: string }) | (DetailViewMeta & { kind: 'detail'; name: string })

/** A Conditional Appearance rule (UI only: the server never enforces visible/enabled). */
export interface AppearanceRuleMeta {
  id: string
  criteria?: Criteria
  /** Member, calculated or collection names; "*" = the whole row / form. */
  targets: string[]
  context: 'any' | 'list' | 'detail'
  priority: number
  visible?: boolean
  enabled?: boolean
  backColor?: string
  fontColor?: string
  bold?: boolean
  italic?: boolean
  strike?: boolean
}

export type CollectionKind = 'oneToMany' | 'aggregated' | 'manyToMany'

/** A collection of an entity (one-to-many association, aggregated parts or many-to-many links). */
export interface CollectionMeta {
  /** Stable id: {Module}.{Entity}.{Name}. */
  id: string
  name: string
  caption: string
  kind: CollectionKind
  /** Entity id of the element (child or many-to-many target); present in meta.entities. */
  entityId: string
  /** One-to-many / aggregated: the element's reference member pointing at the owner. Absent for many-to-many. */
  inverse?: string
  order: number
}

/** The owner object and collection whose elements a list shows (POST /data/{entityId}/{id}/collections/{collection}/query). */
export interface CollectionSource {
  /** Owner entity id. */
  entityId: string
  /** Owner object id. */
  id: string
  /** Collection name. */
  collection: string
}

/** Optimistic-concurrency version of an object (GET/POST/PATCH responses). Sent back as If-Match. */
export const VERSION = '$version'
/** Element counts per collection name (GET /data/{e}/{id}). */
export const COUNTS = '$counts'

export interface NavigationItem {
  entityId: string
  caption: string
  kind: 'entity' | 'telemetry'
}

export interface NavigationGroup {
  /** Stable group name (model value). */
  group: string
  /** Translated group caption (servers before i18n send none: show `group`). */
  caption?: string
  items: NavigationItem[]
}

export interface MetaDocument {
  roles: string[]
  administrative: boolean
  /** Locale the server used for captions and messages ("en", "tr"). */
  locale?: string
  /** Locales the server has texts for. */
  locales?: string[]
  /** The caller's viewer zone (IANA), resolved by the server: user setting ?? zoneinfo claim ?? device (X-Keel-Time-Zone) ?? organization ?? install default; a locked organization zone wins. */
  timeZone?: string
  /** Formatting locale (BCP-47, e.g. "de-CH"): user ?? organization ?? X-Keel-Format-Locale / Accept-Language ?? UI language. */
  formatLocale?: string
  /** First day of the week, resolved by the server (`ui.weekStart`, `auto` → the formatting locale's). */
  weekStart?: 'mon' | 'sun' | 'sat'
  /** Where `formatLocale` comes from: the client trusts it only when a setting (`user`, `tenant`, `app`) chose it. */
  formatLocaleSource?: 'user' | 'tenant' | 'app' | 'header' | 'accept' | 'language'
  /** Where `timeZone` comes from (informational). */
  timeZoneSource?: 'user' | 'claim' | 'device' | 'tenant' | 'app' | 'install'
  /** The organization's zone (cross-site business requests default to it). */
  tenantTimeZone?: string
  /** Present when the server streams change notifications (GET /api/events). */
  live?: { enabled: boolean }
  /** Administrators only: the security tools are on (view-as needs a configured key). */
  securityTools?: { viewAs: boolean }
  /** Role sets that may change the tenant branding (GET|PUT /api/branding). */
  branding?: { canEdit: boolean }
  /** Layered settings are served (GET /api/settings); `canEditTenant`: may change the organization defaults and locks. */
  settings?: { canEditTenant: boolean }
  /** Role sets that may administer the tenant's users (`Keel.$users`: /api/users). */
  users?: { canAdmin: boolean }
  /** Alarm rules the caller can see (absent: no alarms for the caller, or the server serves none). */
  alarms?: import('../alarms/alarmModel').AlarmsMeta
  /** Natural-language filters are served (POST /api/ai/filter/{entity}; `Keel:Ai` active). */
  ai?: { filter: boolean }
  navigation: NavigationGroup[]
  /** Dashboards with at least one widget the caller may see (trimmed per caller). */
  dashboards?: DashboardMeta[]
  /** Entity-independent app actions (`{Module}.App.{Method}`) the caller may run (deny by default; absent when none). */
  appActions?: ActionMeta[]
  entities: EntityMeta[]
}

export interface QueryRequest {
  filter?: Criteria | null
  sort?: SortSpec[]
  select?: string[]
  groupBy?: string | null
  aggregates?: AggregateSpec[]
  take?: number
  after?: string | null
  /** Telemetry: inclusive ISO-8601 range start (mandatory for telemetry). */
  from?: string
  /** Telemetry: ISO-8601 range end (mandatory for telemetry). */
  to?: string
  /** Tree entities: one level of the caller's visible tree (`parent: null` = roots); rows then carry `$hasChildren`. */
  tree?: { parent: string | null }
  /** Anchor zone (IANA) of the filter's relative dates (`today`, `inPeriod`); default the caller's viewer zone. */
  timeZone?: string
  /** Zone of relative periods per row (`business`: each row's business zone); `timeZone` wins. */
  zoneMode?: ZoneMode
}

/** A row or object as returned by the API: member names (and display paths such as "Category.Name") to JSON values. */
export type Row = Record<string, unknown>

export interface RowsPage {
  rows: Row[]
  next: string | null
}

export interface GroupResult {
  /** Absent for totals (no groupBy). */
  key?: Scalar
  count: number
  /** Keyed like "Sum(Price)". */
  aggregates: Record<string, number | null>
}

export interface GroupsPage {
  groups: GroupResult[]
  truncated: boolean
}

export interface LookupPage {
  items: Row[]
  next: string | null
}

/** RFC 9457 problem details as written by Keel. */
export interface ProblemDetails {
  type?: string
  title?: string
  status?: number
  detail?: string
  traceId?: string
  /** Validation errors: member name → messages; "" holds object-level messages. */
  errors?: Record<string, string[]>
  /** Actions: targets that fail the action's TargetCriteria. */
  invalidIds?: string[]
  /** Machine-readable reason, e.g. "concurrency" on a 409 version mismatch, "export.tooManyRows". */
  code?: string
  /** Export row limit (code "export.tooManyRows"). */
  maxRows?: number
}

export * from './criteriaTypes'
export * from './variantTypes'
export * from './securityTypes'
