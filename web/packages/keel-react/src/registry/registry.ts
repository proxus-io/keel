import type { ComponentType, ReactNode } from 'react'
import type { CollectionSource, DataType, EntityMeta, MemberMeta, Row } from '../api/types'
import type { ListColumn } from '../model'
import { controllersFor, type ControllerEntry } from '../controllers/match'
import type { ControllerDefinition, ControllerTarget, ControllerViewInfo } from '../controllers/types'

/** Props every editor receives. Editors are controlled: `value` is the form value (see schema/formValues.ts). */
export interface EditorProps {
  entity: EntityMeta
  member: MemberMeta
  /** Stable DOM id for label association. */
  id: string
  label: string
  value: unknown
  onChange: (value: unknown) => void
  onBlur?: () => void
  readOnly: boolean
  required: boolean
  error?: string
  description?: ReactNode
  /** The loaded object (edit mode), e.g. for a reference's display text ("Category.Name"). */
  object?: Row | null
  /** Grid cells: `label` is the accessible name only (aria-label), no visible label. */
  hideLabel?: boolean
}

export type EditorComponent = ComponentType<EditorProps>

/** Editor keys: a data type, 'reference' (members with meta.reference) or an editor alias ({ alias }). */
export type EditorKey = DataType | 'reference' | { alias: string }

/** Props of a list cell renderer: read-only display of one value (also called for null values). */
export interface CellProps {
  value: unknown
  column: ListColumn
  /** The whole row (e.g. a reference's key next to its display text). */
  row?: Row
  entity?: EntityMeta
}

export type CellComponent = ComponentType<CellProps>

/** Cell keys: a data type, 'reference' (reference columns) or an alias ({ alias }) matched against the member's editor alias. */
export type CellKey = DataType | 'reference' | { alias: string }

export type ViewKind = 'ListView' | 'DetailView'

/** Props of list/detail views and of their overrides; overrides receive the framework default as `Default`. */
export interface ListViewProps {
  entity: EntityMeta
  /** A list of one owner object's collection (detail view tabs) instead of the whole entity. */
  nested?: NestedListOptions
  /** A named list view (`?view=`); default: the entity's list view. */
  viewId?: string
}

/** Options of a nested (collection) list: same grid, sorting, filters, paging, selection and actions as a top-level list. */
export interface NestedListOptions {
  /** Owner and collection whose elements are listed. */
  source: CollectionSource
  /** Heading of the list (rendered as h2). */
  caption: string
  /** Element members whose columns are not shown (the inverse reference to the owner). */
  hiddenMembers?: readonly string[]
  /** "New" (hidden when undefined). */
  onNew?: () => void
  /** Opens a row (default: the element's detail view). */
  onRowOpen?: (row: Row) => void
  /** Rows can be selected even when the element has no server actions (e.g. for Unlink). */
  selectable?: boolean
  /** Extra toolbar buttons, given the selected rows and a function that clears the selection. */
  renderActions?: (selected: readonly Row[], clearSelection: () => void) => ReactNode
  /** Called when a server action on the elements failed; return true when handled. */
  onActionError?: (error: unknown) => boolean
}

export interface DetailViewProps {
  entity: EntityMeta
  /** Object key; undefined in create mode. */
  id?: string
  /** Extra content rendered below the form, with live form values (used by overrides, e.g. computed panels). */
  renderExtra?: (ctx: DetailExtraContext) => ReactNode
  /** A named detail view (`?view=Inventory.Product.Quick.DetailView`); default: the entity's detail view. */
  viewId?: string
}

export interface DetailExtraContext {
  entity: EntityMeta
  values: Record<string, unknown>
  object: Row | null
  mode: 'create' | 'edit'
}

export type ViewOverride<P> = ComponentType<P & { Default: ComponentType<P> }>

/** Slot names rendered by the framework views. Apps may add their own names and render them with <Slot>. */
/** Slots: views (`listView.toolbar`, `detailView.header`, `actionBar`) and the shell (`shell.headerStart`, `shell.header` / `shell.headerEnd`
 * on the right of the header, `shell.navFooter` below the navigation, `shell.footer` — the footer appears only when filled). */
export type SlotName =
  | 'listView.toolbar'
  | 'detailView.header'
  | 'actionBar'
  | 'shell.header'
  | 'shell.headerStart'
  | 'shell.headerEnd'
  | 'shell.navFooter'
  | 'shell.footer'
  | (string & {})

export interface SlotProps {
  entity?: EntityMeta
  object?: Row | null
  [key: string]: unknown
}

interface SlotEntry {
  component: ComponentType<SlotProps>
  entityId?: string
  order: number
}

/**
 * Component registry: editors by data type / alias, view overrides by view id and slot contributions. Lookups are plain
 * map reads keyed by metadata strings; nothing is discovered at runtime.
 */
export class KeelRegistry {
  private readonly editors = new Map<string, EditorComponent>()
  private readonly cells = new Map<string, CellComponent>()
  private readonly views = new Map<string, ComponentType<never>>()
  private readonly slots = new Map<string, SlotEntry[]>()
  private readonly panels = new Map<string, PanelComponent>()
  private readonly controllers: ControllerEntry[] = []

  /**
   * Registers a view controller (XAF ViewController): activated for every list / detail view matching `target` (entity, view kind,
   * view id, `when`; no target = every view), in `target.order` then registration order. See README "Controllers".
   */
  registerController(controller: ControllerDefinition): this
  registerController(target: ControllerTarget, controller: ControllerDefinition): this
  registerController(target: ControllerTarget | ControllerDefinition, controller?: ControllerDefinition): this {
    const entry = controller === undefined
      ? { target: {}, definition: target as ControllerDefinition }
      : { target: target as ControllerTarget, definition: controller }
    this.controllers.push({ ...entry, index: this.controllers.length })
    return this
  }

  /** The controllers of a view, in activation order. */
  controllersFor(view: Omit<ControllerViewInfo, 'instanceId'>): ControllerDefinition[] {
    return this.controllers.length === 0 ? [] : controllersFor(this.controllers, view)
  }

  registerEditor(key: EditorKey, component: EditorComponent): this {
    this.editors.set(editorKey(key), component)
    return this
  }

  /** Resolution order: editor alias → reference → data type. */
  editorFor(member: MemberMeta): EditorComponent | undefined {
    if (member.editorAlias) {
      const byAlias = this.editors.get(editorKey({ alias: member.editorAlias }))
      if (byAlias) return byAlias
    }
    if (member.reference) {
      const reference = this.editors.get('reference')
      if (reference) return reference
    }
    return this.editors.get(member.dataType)
  }

  /** Registers a list cell renderer (grid, tree list) by data type, 'reference' or alias. */
  registerCell(key: CellKey, component: CellComponent): this {
    this.cells.set(editorKey(key), component)
    return this
  }

  /**
   * The cell renderer of a column; resolution order as for editors: the member's alias (`[Member(EditorAlias = "...")]`) →
   * reference (columns of a reference member, display path or key) → data type of the shown value. Undefined: the plain text.
   */
  cellFor(column: ListColumn): CellComponent | undefined {
    const alias = column.member.editorAlias
    const byAlias = alias ? this.cells.get(editorKey({ alias })) : undefined
    if (byAlias) return byAlias
    if (column.isReferencePath || column.member.reference) {
      const reference = this.cells.get('reference')
      if (reference) return reference
    }
    return this.cells.get(column.dataType)
  }

  /**
   * Registers a view override. `viewId` is the full meta view id ("Inventory.Product.DetailView") or the short form
   * "<EntityName>.<ViewKind>" ("Product.DetailView").
   */
  registerView<P extends ListViewProps | DetailViewProps>(viewId: string, component: ViewOverride<P>): this {
    this.views.set(viewId, component as ComponentType<never>)
    return this
  }

  /**
   * The override of a view: by the full id of the shown view (a named view's id when `viewId` is given), then for named views the
   * short form "<EntityName>.<Name>.<ViewKind>", then "<EntityName>.<ViewKind>".
   */
  viewFor<P>(entity: EntityMeta, kind: ViewKind, viewId?: string): ViewOverride<P> | undefined {
    const viewKind = kind === 'ListView' ? 'list' : 'detail'
    const named = viewId ? entity.views?.find((v) => (v.id === viewId || v.name === viewId) && v.kind === viewKind) : undefined
    const fullId = named?.id ?? viewId ?? (kind === 'ListView' ? entity.listView.id : entity.detailView.id)
    const name = named?.name
    return (this.views.get(fullId) ??
      (name ? this.views.get(`${entity.name}.${name}.${kind}`) : undefined) ??
      this.views.get(`${entity.name}.${kind}`)) as ViewOverride<P> | undefined
  }

  get viewIds(): string[] {
    return [...this.views.keys()]
  }

  /** Registers the component of a layout panel by name (`history` is built in; replacing it is allowed). */
  registerPanel(name: string, component: PanelComponent): this {
    this.panels.set(name, component)
    return this
  }

  panelFor(name: string): PanelComponent | undefined {
    return this.panels.get(name)
  }

  /** Adds a component to a slot, optionally only for one entity. */
  registerSlot(name: SlotName, component: ComponentType<SlotProps>, options: { entityId?: string; order?: number } = {}): this {
    const list = this.slots.get(name) ?? []
    list.push({ component, entityId: options.entityId, order: options.order ?? 0 })
    list.sort((a, b) => a.order - b.order)
    this.slots.set(name, list)
    return this
  }

  slotComponents(name: SlotName, entityId?: string): ComponentType<SlotProps>[] {
    return (this.slots.get(name) ?? []).filter((s) => !s.entityId || s.entityId === entityId).map((s) => s.component)
  }
}

const editorKey = (key: EditorKey | CellKey): string => (typeof key === 'string' ? key : `alias:${key.alias}`)

/** Props of a layout panel (`panel:<name>` node of a detail layout): rendered for a saved object only. */
export interface PanelProps {
  entity: EntityMeta
  id: string
  /** The loaded object. */
  object: Row
}

export type PanelComponent = ComponentType<PanelProps>

/** Module shape produced by `import.meta.glob('./overrides/**\/*.tsx', { eager: true })`. */
export type OverrideModules = Record<string, { default: ComponentType<never> }>

/** "./overrides/inventory/Product.DetailView.tsx" → "Product.DetailView". */
export const viewIdFromPath = (path: string): string | null => {
  const file = path.split('/').pop() ?? ''
  const match = /^(.+\.(?:ListView|DetailView))\.tsx$/.exec(file)
  return match?.[1] ?? null
}

/**
 * Registers every override module by its file name: "<ViewId>.tsx" overrides the view with that id. Files whose names
 * do not end in ".ListView.tsx" / ".DetailView.tsx" are ignored (helpers may live next to overrides).
 */
export const registerViewOverrides = (registry: KeelRegistry, modules: OverrideModules): string[] => {
  const registered: string[] = []
  for (const [path, module] of Object.entries(modules)) {
    const viewId = viewIdFromPath(path)
    if (!viewId || !module.default) continue
    registry.registerView(viewId, module.default as ViewOverride<ListViewProps>)
    registered.push(viewId)
  }
  return registered.sort()
}
