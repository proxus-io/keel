# Keel

Keel is a model-driven application framework for .NET 10 / C# 14, in the spirit of DevExpress XAF but built for
Native AOT. You write C# entity classes and role definitions. Roslyn source generators then produce the metadata registry,
SQL binders, JSON writers, DDL, a TypeScript client and the UI metadata at compile time. The runtime uses no reflection.
A React UI renders list and detail views from that metadata, and you can override any view, editor or slot.

- Backend: ASP.NET Core minimal APIs (`RequestDelegate`s, no MVC, no interceptors), Npgsql for PostgreSQL entities and the
  ClickHouse HTTP interface for `[Telemetry]` data. `src/*` publishes with Native AOT with zero IL2xxx/IL3xxx warnings
  (`scripts/aot-check.sh`).
- Security: type, member and object permissions are compiled into SQL predicates. PostgreSQL RLS and ClickHouse row policies
  isolate tenants as a second layer.
- Frontend (`web/`): React 19, TanStack Query/Router/Table/Virtual, Mantine 9, react-hook-form + zod. Every UI dependency is
  MIT or Apache-2.0.

Background, sources and measurements: [docs/research/feasibility-report.md](docs/research/feasibility-report.md) (Turkish) and
[bench/RESULTS.md](bench/RESULTS.md). Step-by-step setup (Turkish): [docs/getting-started.md](docs/getting-started.md).

## Repository layout

| Path | Contents |
|---|---|
| `src/Keel.Abstractions` | Attributes (`[Entity]`, `[Telemetry]`, `[Reference<T>]`, `[Member]`, ...), metadata, criteria, roles |
| `src/Keel.Generators` | Incremental generators (entities, modules, host) and diagnostics `KEEL001…` |
| `src/Keel.Runtime` | SQL compiler (PostgreSQL / ClickHouse dialects), security engine, JSON readers/writers |
| `src/Keel.Data.Postgres`, `src/Keel.Data.ClickHouse` | Executors, DDL, migrations, telemetry ingest |
| `src/Keel.AspNetCore` | `AddKeel()`, `MapKeel()`, `MapKeelHealth()`, authentication, options |
| `src/Keel.Tooling` | The `keel` command set (emit, migrate, ch apply, bootstrap-roles) |
| `samples/` | Sample modules (Inventory, Telemetry, Security) and `Sample.Host` |
| `web/packages/keel-react`, `web/apps/sample` | UI runtime library and the sample app |
| `tests/`, `bench/`, `scripts/`, `deploy/` | Tests, benchmarks, scripts, local stack (docker compose + Keycloak) |

## Prerequisites

.NET SDK 10 (`global.json`), Node.js ≥ 22.12, and Docker for the local stack and the Testcontainers tests.

```bash
scripts/dev-stack.sh                                   # PostgreSQL 18, ClickHouse 26.8, Keycloak; roles, migrations, seed
ASPNETCORE_ENVIRONMENT=Development dotnet run --project samples/Sample.Host   # API on :5080
cd web && npm install && npm run dev                   # UI on :5173 (users admin/alice/sam/victor/tina, password "keel")
```

## Developer loop (`keel dev`)

One command, run from the host project directory, prepares everything and runs the host and the UI together:

```bash
cd samples/DemoCenter.Host && dotnet build
dotnet bin/Debug/net10.0/DemoCenter.Host.dll keel doctor          # read-only checks: SDK, Node/npm, Docker, project, migrations, ports
dotnet bin/Debug/net10.0/DemoCenter.Host.dll keel dev --dry-run   # print the plan only
dotnet bin/Debug/net10.0/DemoCenter.Host.dll keel dev [--seed]    # or: scripts/dev.sh demo [--seed]   (Sample.Host: scripts/dev.sh)
```

`keel dev` starts the configured compose services that are not running (running containers are never recreated; `--no-docker` skips
this), creates the database if missing (`keel db ensure`), ensures the roles, applies migrations and the ClickHouse schema, optionally
seeds (`--seed`), emits the TypeScript clients, then runs `dotnet watch` and `npm run dev` with prefixed output (`[api]`, `[web]`) until
Ctrl+C. After every rebuild it re-emits the clients and re-checks the model. A model change is never turned into a migration silently:
it prints a hint to run `keel migrate diff <name>`, or pass `--auto-migrate <name>`. Other flags: `--no-ui`, `--no-watch` (`dotnet run`).
Configuration is the `Keel:Dev` section of `appsettings.Development.json` (`Web:AppDir`, `Web:GeneratedDir`, `Web:Url`,
`Docker:ComposeFile`, `Docker:Services`, `Seed:Command`, `HotReload`, `PersonasUrl`, `Links`); it is validated before anything runs.

## Your first entity in five minutes

1. **Declare it** in a module project. A module project imports `src/Keel.Generators/build/Keel.Generators.props` and has
   `[assembly: Keel.KeelModule("Inventory")]`:

   ```csharp
   [Entity(DisplayMember = nameof(Name))]
   public sealed partial class Supplier
   {
       public Guid Id { get; set; }                       // key: a non-nullable Guid named Id (or marked [Key])
       [StringLength(120)] public string Name { get; set; } = "";
       [Reference<Category>] public Guid? CategoryId { get; set; }
       [Member(EditorAlias = "sku")] public string Code { get; set; } = "";
   }
   ```

   Build. The generator emits `Supplier.Descriptor`, `Supplier.EntityId`, `Supplier.Fields.*` and the binders. Mistakes are
   reported as build errors, for example KEEL009 for a reference to something that is not an `[Entity]`.
   `[Telemetry("Timestamp", OrderBy = [...], TtlDays = 365)]` classes go to ClickHouse instead. They cannot use `[Reference]`,
   because telemetry cannot join entity tables, so store a plain `Guid`.
2. **Grant access** in a `[KeelRoles]` method, e.g. `.Allow(Supplier.EntityId, Read | Write | Create | Navigate)`. See
   [Permission model](#permission-model).
3. **Create the migration.** Run this from the host project directory: `keel migrate` resolves `Keel:Database:Directory`
   (default `db`) against the **current working directory** and prints the absolute path it uses.

   ```bash
   cd samples/Sample.Host
   dotnet run --no-launch-profile -- keel migrate diff add_supplier   # db/migrations/<ts>_add_supplier.sql + db/snapshot.json
   dotnet run --no-launch-profile -- keel migrate apply               # as keel_owner (ConnectionStrings:KeelOwner)
   ```

   When `db/snapshot.json` is missing, `migrate diff` stops with an error instead of starting a new history. This catches a
   command run from the wrong directory. The very first migration of a new project needs `--init`. Destructive changes
   (dropped columns or tables) need `--allow-destructive`. `KEEL_MIGRATION=<name> scripts/dev-stack.sh` does diff + apply
   for the sample.
4. **Regenerate the TypeScript client** and commit it:

   ```bash
   cd web && npm run generate      # = keel emit ts web/apps/sample/src/generated (keel.g.ts + keel.model.g.json)
   ```

   `tests/Keel.AspNetCore.Tests/GeneratedClientTests` fails when the committed files are out of date with the model.
5. **Open the UI.** The navigation, list view (server-side sorting, filtering, grouping, keyset infinite scrolling), detail
   form (zod validation from the metadata) and lookups appear without any UI code.

## Customizing the UI

The app registry is in `web/apps/sample/src/registry.ts`:

- **View overrides by file name**: `src/overrides/<ViewId>.tsx` replaces the view with that id, for example
  `overrides/Product.DetailView.tsx` or `overrides/Inventory.Product.ListView.tsx`. Vite's `import.meta.glob` collects them at
  build time. The default export receives the view props plus `Default`, the framework view, so it can wrap the default
  instead of replacing it.
- **Editor aliases**: `[Member(EditorAlias = "sku")]` on the C# member plus `registry.registerEditor({ alias: 'sku' }, SkuEditor)`.
  Editors resolve by alias, then by reference (lookup), then by data type.
- **Slots**: `registry.registerSlot('actionBar', CopyLinkAction, { entityId })`. Further slots are `listView.toolbar` and
  `detailView.header`.

### Grid columns and custom cells

Users resize columns (drag the header edge; double-click resets; arrow keys on the focused handle), reorder them (drag a header,
or the arrows in the column chooser and the column menu) and freeze them left or right (column menu). The column menu also picks a
footer total (count, sum, average, min, max): the server computes it over the whole filtered set with the caller's permissions, so
a member the user cannot read never yields a total. All of it is kept per view on the device and saved in the user's variants
(`columns[].width/pin` in display order, `totals`). A view declares default totals in C#:
`l.Column(Order.Fields.Total, summary: AggregateFunction.Sum)`.

List cells resolve like editors: alias (the member's `EditorAlias`) → reference → data type. Built-ins: booleans (check / cross /
empty), enum badges (state colors for state members), reference links to the detail view, and a progress bar for the `progress` and
`percent` aliases (scaled by `[Range]`, default 0..100). Register your own:

```tsx
registry
  .registerCell({ alias: 'rating' }, ({ value }) => <>{'★'.repeat(Number(value ?? 0))}</>)
  .registerCell({ alias: 'priority' }, enumBadgeCell({ High: 'red', Normal: 'blue' }))
```

The new grid parts read `--keel-grid-pinned-bg`, `--keel-grid-pinned-shadow`, `--keel-grid-resize-color` and `--keel-grid-footer-bg`,
so themes (the Fluent preset included) restyle them without touching the components.

### Controllers

View controllers are the client-side counterpart of XAF's `ViewController`. A controller activates for the views that match its
target and reacts to their lifecycle. It does not render a view of its own.

```ts
registry
  .registerController({ view: 'detail' }, copyLinkController)                       // every detail view
  .registerController({ entity: 'Demo.Ticket', view: 'detail' }, () => ({          // a factory: per-view state
    currentObjectChanged: (ctx) => apply(ctx),
    objectChanged: (ctx, { member, value, previous }) => { if (member === 'Priority') apply(ctx) },
    saving: async (ctx, e) => { if (!(await ctx.confirm('Save anyway?'))) e.cancel('Not saved.') },
  }))
  .registerController({ entity: ['Ticket', 'Demo.Issue'], view: 'list', order: -1 }, {
    selectionChanged: (ctx, rows) => ctx.setActionState('Demo.Ticket.Close', mixed(rows) ? { disabled: true, reason: '…' } : null),
  })
```

- **Target**: `entity` (an id or name, or an array of them), `view` (`'detail' | 'list' | 'any'`), `viewId` (the full view id) and
  `when(view)`. With no target, the controller applies to every list and detail view. Controllers run in `order`, then in
  registration order. The same order applies to activation, events, cancelation and merging.
- **Lifecycle**: `activated(ctx)` runs once per view instance: a page, a tab, the drawer or a split pane. Switching tabs does not
  activate it again, because inactive tabs stay mounted. It may return a cleanup, which is the Deactivated handler. When the
  controller deactivates, everything it set is removed: member and action states, and the client actions it added. A factory
  (`() => controller`) gives each view its own state. StrictMode's double effects deactivate the first activation before
  activating again.
- **Events** run outside render:
  - `objectChanged`: a user edit, or a `ctx.setValue` call, of a top-level member. It does not fire on load or reset.
  - `currentObjectChanged`: in a detail view, when the object is loaded or switched (also for the create defaults). In a list, when
    the single selected row changes.
  - `selectionChanged`: in a list.
  - `saving`: runs before validation. It may be async. It can cancel the save with a message, or change values with `ctx.setValue`.
  - `saved`.
  - `actionExecuting` and `actionExecuted`: for server actions, state transitions and client actions. `actionExecuting` may be
    async and may cancel.
- **Context**: `view` (id, kind, entity metadata, mode), `object` (a read-only snapshot), `selection`, `getValue` / `setValue`,
  `setMemberState(member, { hidden, readOnly, required, caption })`, `setActionState(id, { hidden, disabled, reason })`,
  `addAction({ id, caption, icon, target: 'actionBar' | 'toolbar' | 'menu', selection, run })`, `notify`, `confirm`, `navigate`,
  `api`, `t` and `refresh`. `setValue` works like a user edit: the form becomes dirty, the field is validated and the
  unsaved-changes guard applies. Action ids are server action ids (including transitions), client action ids, or `keel.save`,
  `keel.new`, `keel.delete` and `keel.refresh`.

**Precedence (restrict only).** Server security trimming always wins: an unreadable member is not in the form, and a member the
caller cannot write stays read-only. Conditional Appearance applies next. A controller can only restrict further. `hidden`,
`readOnly`, `required` and `disabled` combine with OR across controllers, and `false` never lifts another controller's or the
appearance's restriction. A controller cannot show a member that appearance hides, or enable one that is disabled. For captions,
the last controller in order wins. For disabled actions, the first reason is shown. Action restrictions are UI only: the server
still checks permissions and target criteria. A `required` member that is visible and empty fails client validation. The server
does not know about this rule; add a `[RuleCriteria]` when the rule must hold for every writer.

Lists: member states only hide columns, and `setValue` does nothing. Tree and board modes have no selection, so they raise no
selection events. Their toolbar and action bar still show client actions and action states. Lists without server actions get row
selection when an active controller handles `selectionChanged` or adds a client action that needs targets.

| XAF | Keel |
| --- | --- |
| `ViewController<DetailView>` / `ObjectViewController<ListView, T>` | `registerController({ view: 'detail' \| 'list', entity: T })` |
| `TargetObjectType`, `TargetViewId`, `TargetViewType` | `entity`, `viewId`, `view` |
| `Activated` / `Deactivated` | `activated(ctx)` and the cleanup it returns |
| `View.CurrentObjectChanged`, `View.SelectionChanged` | `currentObjectChanged`, `selectionChanged` |
| `ObjectSpace.ObjectChanged` | `objectChanged(ctx, { member, value, previous })` |
| `ObjectSpace.Committing` (cancel) / `Committed` | `saving(ctx, e)` with `e.cancel(message)` / `saved` |
| `Action.Executing` / `Executed` | `actionExecuting` (with `e.cancel()`) / `actionExecuted` |
| `Action.Enabled["key"] = false`, `Action.Active["key"]` | `ctx.setActionState(id, { disabled, reason })`, `{ hidden }` (the key is the controller) |
| `SimpleAction` in a controller | `ctx.addAction({ id, caption, run })` |
| `ItemsDisplayAppearance` / `IAppearanceEnabled` from code | `ctx.setMemberState(member, { hidden, readOnly, required, caption })` |

## Business logic, validation and actions

All writes, including the generic `POST`/`PATCH`/`DELETE` endpoints and server actions, go through a `KeelSession`. A session is
a secured unit of work in one PostgreSQL transaction. It uses an identity map and snapshot change tracking (no proxies), and an
`UPDATE` writes only the changed columns. Server code gets the same security as the generic API:

```csharp
await using var session = runtime.OpenSession(user);               // or KeelCall.OpenSession() in an endpoint
var p = await session.GetAsync<Product>(id, forUpdate: true);      // also QueryAsync, StreamAsync, FindObjectAsync, Create<T>(), Delete(obj)
p!.Price = 20m;
await session.CommitAsync();                                       // logic → validation → permission-checked writes → commit → OnSaved
await using var system = runtime.CreateSystemSession(tenantId, "nightly repricing");   // reason is required and logged (event 20)
```

**Entity logic** (`EntityLogic<T>`, registered by the generator; no DI scanning):

```csharp
public sealed class ProductLogic : EntityLogic<Product>
{
    public override void OnCreated(Product p, LogicContext ctx) { p.Status = ProductStatus.Draft; p.OwnerId = ctx.User.UserId; }
    public override ValueTask OnSaving(Product p, SaveContext ctx) { if (ctx.IsNew || ctx.ChangedMembers.Count > 0) p.UpdatedAt = ctx.Now; return default; }
    public override void Validate(Product p, ValidateContext ctx) { if (p.Price < p.Cost) ctx.Error(nameof(p.Price), "Price below cost."); }
    // OnSaved (after the commit; failures are logged) and OnDeleting (ctx.Veto("...") ⇒ 400) are also available.
}
```

`OnCreated` also feeds `GET /api/data/{entity}/new`, which the create form uses for its defaults. Values set by entity logic
(`OnCreated`, `OnSaving`, objects the logic loads) are **trusted for member writes only**. They may set a member the caller
cannot write in a body (for example `UpdatedAt`, which is `ReadOnly`, or `Product.Stock` updated by `StockMovementLogic`).
The entity-level permission (Write/Create/Delete), the object scope and reference checks still apply. Changes made by action
code are the caller's changes and are not trusted. `[Calculated(nameof(Price), nameof(Cost))] public decimal Margin => Price - Cost;`
is computed on the server. It is read-only, not stored and not queryable, and it is hidden when any of its `DependsOn`
members is unreadable.

**Validation** runs before any write. A failure returns 400 with
`errors: { "Price": ["..."], "": ["object-level message"] }`, and the React detail view shows the messages on the fields. It
checks:

- data annotations of every written member, including values set by logic;
- `[Unique(Message = ...)]`, which also gets a tenant-scoped unique index `uq_{table}_{column}` through `keel migrate`;
- `[RuleCriteria(json, Message, Member, Context = Save|Delete)]`;
- `EntityLogic.Validate`.

A unique violation reveals only that the value exists in the tenant, never which object holds it.

**Actions** are `[Action]` methods on an `EntityActions<T>` class with id `{Module}.{Entity}.{Method}`:

```csharp
[Action(Selection = Selection.Multiple, TargetCriteria = """{"field":"Status","op":"eq","value":"Draft"}""")]
public ValueTask Activate(ActionContext<Product> ctx) { foreach (var p in ctx.Targets) p.Status = ProductStatus.Active; return default; }
[Action(Category = "Pricing")] public ValueTask AdjustPrice(ActionContext<Product> ctx, PriceAdjustment parameters) { ... }  // popup: [ParametersObject] class
[Action] public ValueTask SetStatus(ActionContext<Product> ctx, ProductStatus status) { ... }                             // single choice (enum or string + Choices)
```

`POST /api/actions/{id}` takes `{ "ids": [...], "parameters": {...} }` and returns
`{ "message", "refresh", "affected", "navigateTo" }`:

- The targets are loaded with the caller's read predicate, plus the write predicate for `RequiredOperation = Write` (the
  default), and locked. An id that is missing, unreadable or not writable returns 404.
- A target that fails `TargetCriteria` returns 400 with `invalidIds`.
- The parameters are validated like a body. An unknown parameter returns 400.
- The action and its commit run in one transaction.

`RoleBuilder.AllowAction(id)` / `DenyAction(id)` control actions. A deny in any role wins, even over an administrative role.
Without either, an action follows the entity's Read or Write permission. `AllowAction` never grants data access. `/api/meta`
lists only the actions the caller may run. `GET /api/data/{entity}/{id}` returns `$actions`, the actions runnable on that
object (permissions and TargetCriteria). The UI shows them in the ActionBar:

- grid checkboxes with Shift+click ranges and select-all of the loaded rows;
- confirmation modals;
- generated popup forms;
- single-choice menus.

**State machines** are `EntityStateMachine<T, TState>` classes over a non-nullable enum member (see
`Sample.Inventory/Logic/PurchaseOrderStateMachine.cs`). Each transition becomes the action
`{Entity}.StateMachine.{Member}.{Transition}`, so it uses the same endpoint, `AllowAction`/`DenyAction` and audit. `.When(criteria)`
guards are checked in SQL. `.RequireReason()` makes the body's `"reason"` mandatory, and the reason is recorded in the audit log.
The state member changes only through transitions (403 `keel.forbidden.stateMember`) unless a role has `.AllowSetState()`, or the
machine uses `DirectEdit(StateDirectEdit.Administrators)` and the caller is an administrator. The UI shows a status badge and a "Change
status" menu in the detail view and on the list selection.

Client-side `actionBar` slot actions keep working next to them.

**Optimistic concurrency.** `GET /api/data/{entity}/{id}` (and POST/PATCH results) return `$version` (PostgreSQL `xmin`) and an
`ETag`. `PATCH`, `DELETE`, single-object actions and `link`/`unlink` accept `If-Match: "<version>"`; a stale version returns 409
with `code: "concurrency"` and the UI offers a reload. Sessions always update/delete loaded objects `WHERE xmin = <loaded version>`
(`session.ExpectVersion(obj, v)`, `session.GetVersion(obj)`). Without `If-Match` a request is last-writer-wins.
`EntityLogic.Validate` receives a `ValidateContext` (renamed from `ValidationContext`, which clashed with DataAnnotations).

Limitation: calculated members are available in get-by-id, `/new`, write results and aggregated collection rows, not in other
lists or criteria.

### Global logic

`GlobalLogic` has the same hooks as `EntityLogic<T>`, but it runs for **every** entity (XAF: a controller that handles the
events of every object). Each hook receives the object as `IKeelEntityObject`. `obj.Entity` is its descriptor, and
`obj.GetValue(..)` / `obj.SetValue(..)` read and write members through the generated accessors, without reflection.
`AppliesTo(EntityDescriptor)` filters the entities. It is evaluated once per entity at startup, never per row:

```csharp
public sealed class StampModifiedLogic : GlobalLogic
{
    public override int Order => 0;   // lower runs first; equal orders run by full type name
    public override bool AppliesTo(EntityDescriptor e) => e.FindMember("ModifiedAt") is { DataType: DataType.DateTime };
    public override ValueTask OnSaving(IKeelEntityObject obj, SaveContext ctx)
    {
        if (!ctx.IsNew && ctx.ChangedMembers.Count > 0) obj.SetValue("ModifiedAt", ctx.Now);
        return default;
    }
}
```

The generator registers global logic like entity logic. Global logic declared in one module also applies to the entities of
other modules. For one entity, the hooks run in this order:

1. global logic, by `Order` and then by type name;
2. interface logic;
3. the entity's own `EntityLogic<T>`, which runs last and so has the last word.

Writes made by global logic follow the trust rules of entity logic. Logic may set `ReadOnly` members, but the entity
permission, the object scope and reference checks still apply. Telemetry entities have no session logic.

### Logic and actions for interfaces

`InterfaceLogic<T>` and `InterfaceActions<T>` target an interface, or an `[EntityBase]` class, instead of one entity. At
compile time the generator binds them to every `[Entity]` of the module that implements `T`. The runtime never scans types:

```csharp
public interface ILockable { bool Locked { get; set; } }
[Entity] public partial class Vehicle : ILockable { ... }
[Entity] public partial class Tool : ILockable { ... }

public sealed class LockableLogic : InterfaceLogic<ILockable>
{
    public override void Validate(ILockable obj, ValidateContext ctx) { ... }
}
public sealed class LockableActions : InterfaceActions<ILockable>
{
    [Action(Selection = Selection.Multiple, TargetCriteria = """{"field":"Locked","op":"eq","value":false}""")]
    public ValueTask Lock(ActionContext<ILockable> ctx) { foreach (var o in ctx.Targets) o.Locked = true; return default; }
}
```

Each action is expanded into one action per entity, with the usual id `{Module}.{Entity}.{Method}` (`Demo.Vehicle.Lock`,
`Demo.Tool.Lock`). Each copy follows its own entity's permissions, TargetCriteria and audit. The group id
`{Module}.*.{Method}` (`Demo.*.Lock`) allows or denies every copy at once in `AllowAction` / `DenyAction`. A deny of the
group or of one copy still wins.

The generator reports these errors:

- KEEL064: no entity implements `T`.
- KEEL065: `T` is an `[Entity]` or a plain class.
- KEEL066: an expanded id collides with another action of the entity.

### App actions

`AppActions` methods are actions with **no entity and no targets** (XAF: WindowController actions). Their id is
`{Module}.App.{Method}`:

```csharp
public sealed class DemoAppActions : AppActions
{
    [Action(Caption = "Recalculate demo KPIs")]
    public async ValueTask RecalculateKpis(AppActionContext ctx, KpiParameters parameters) { ... ctx.Message = "..."; }
}
```

An app action takes an optional `[ParametersObject]` popup or a single-choice parameter, and an optional confirmation.
`AppActionContext` gives the caller's `Session`, `User`, `Now`, `Services`, `Message`, `NavigateTo` and `Veto`.

- **Deny by default.** Only an administrative role or `AllowAction("Demo.App.RecalculateKpis")` may run an app action. An
  `AllowAllByDefault` policy does not grant it, and `DenyAction` still wins.
- `/api/meta` lists the runnable ones under `appActions`. The React shell shows them in the header **Actions** menu and in the
  command palette.
- `POST /api/actions/{id}` runs one with `{ "ids": [], "parameters": {...} }`. The call is audited as `Keel.AppAction`, is
  listed in the OpenAPI document, and is blocked in ViewAs.
- KEEL067 reports an app action with `Selection`, `TargetCriteria` or `RequiredOperation`, and a module with an entity named
  `App`.

Coming from XAF:

| XAF | Keel |
| --- | --- |
| `ObjectSpace.Committing` / `ObjectSaving` in a controller for every type | `GlobalLogic` (`OnSaving`, `Validate`, `OnDeleting`, ...) |
| `ViewController<ObjectView>` with `TargetObjectType = typeof(IMyInterface)` | `InterfaceLogic<T>` / `InterfaceActions<T>` (expanded per entity) |
| `ViewController<T>` actions | `EntityActions<T>` |
| `WindowController` actions (main window) | `AppActions` (header Actions menu, command palette) |
| `Controller.Active` / `TargetObjectType` conditions | `AppliesTo`, `TargetCriteria`, `AllowAction` / `DenyAction` |

## Auto numbering

`[AutoNumber]` gives a member a document number assigned by the server, per tenant, in the commit transaction:

```csharp
[StringLength(20), AutoNumber("PO-{yyyy}-{0000}"), Unique] public string Number { get; set; } = "";          // PO-2026-0001, yearly reset
[AutoNumber(Scope = "{yyyy}")] public long Sequence { get; set; }                                             // plain counter, yearly
[AutoNumber("SO-{yy}{MM}-{000}", When = AutoNumberWhen.OnTransition, Transition = "Accept")] public string? OrderNumber { get; set; }
```

- Pattern tokens: `{yyyy}` `{yy}` `{MM}` `{dd}` (the session time in `Keel:Numbering:TimeZone` when set, else the tenant's zone from
  `KeelOptions.NumberingTenantTimeZone` (code), else the organization's `time.zone`, else `Keel:Time:DefaultZone`), one counter `{0}`…`{000000000000000000}` (zero-padded to its width), literal text, `{{`/`}}`.
  Integer members (`int`, `long`) take no pattern. The counter restarts per scope: the pattern without its counter (`PO-2026-`), or
  the explicit `Scope` (`""` = never). Invalid patterns, a missing counter, a wrong member type, keys, references, files, a pattern
  longer than `[StringLength]` and non-nullable `OnTransition` members are build errors KEEL032 / KEEL033.
- Counters live in `keel.number_sequence (tenant_id, entity_id, member, scope, last_value)` with tenant RLS (`keel migrate diff` adds
  it). The commit increments them with `INSERT … ON CONFLICT … DO UPDATE … RETURNING` after the `OnSaving` rounds and before
  validation, so `[Unique]`, rules and `Validate` see the number. Concurrent commits of the same scope wait for each other on the
  counter row until they commit: numbers are unique and gapless, and a rolled-back commit leaves no gap. That also serializes the
  creates of one scope per tenant, which is the price of gapless numbers.
- The member is owned like a state member: it is `ReadOnly` in meta, OpenAPI and the TypeScript client, no role (administrators
  included) may write it, and a body that sends it gets 403 `keel.forbidden.autoNumber` on create and update. Values set by entity
  logic (`OnCreated`, `OnSaving`) and by system sessions (imports) are kept; only empty values (null, `""`, 0) are numbered. The
  assigned value is audited like any write. The UI shows "(auto)" in the empty field of a new object.
- `When = AutoNumberWhen.OnTransition` numbers the member when the named state-machine transition commits (the member must be
  nullable). An unknown transition stops the host at startup.

## Collections (master-detail)

Collections are declared on the parent class; entities stay plain objects (no lazy collection properties):

```csharp
[Entity]
[Collection<StockMovement>(nameof(StockMovement.ProductId), Name = "Movements")]   // one-to-many, inverse [Reference<Product>]
[ManyToMany<Tag>(Name = "Tags")]                                                      // hidden link table inventory.product_tag
public sealed partial class Product { ... [Reference<Category>(OnDelete = DeleteBehavior.SetNull)] public Guid? CategoryId { get; set; } }

[Entity, Collection<PurchaseOrderLine>(nameof(PurchaseOrderLine.OrderId), Name = "Lines", Aggregated = true)]
public sealed partial class PurchaseOrder { ... }   // the line's OrderId must be [Reference<PurchaseOrder>(OnDelete = DeleteBehavior.Cascade)]

var lines = await session.LoadCollectionAsync(order, PurchaseOrder.Collections.Lines);   // stored + pending changes
await session.LinkAsync(product, Product.Collections.Tags, [tagId]);                     // UnlinkAsync likewise
```

The generator validates the inverse reference (KEEL022: missing, wrong target, ambiguous, cross-store telemetry, aggregated
without cascade; KEEL023: `SetNull` on a non-nullable member) and emits `CollectionDescriptor`s with stable ids
`{Module}.{Entity}.{Name}`. API:

- `POST /api/data/{entity}/{id}/collections/{name}/query`: the normal QueryRequest (rows with keyset, groups) over the elements the
  caller can read. An unreadable or missing owner, an unknown collection or an unreadable element entity is 404. `GET {id}` returns
  `$counts` (readable elements per collection); `/api/meta` lists `collections` whose element entity is readable.
- `POST .../collections/{name}/link` / `unlink` with `{"ids":[..]}` returns `{"affected":n}` (many-to-many). It needs Write on the
  owner (404 otherwise) and Read on every target: missing, foreign-tenant and unreadable ids all get the same 400.
- Aggregated parts are saved with the owner in one transaction: `"Lines": [{new}, {"Id":..,changes}, {"Id":..,"$delete":true}]` in
  the owner's POST/PATCH body. The element's own permissions apply per line; nothing is inherited from the owner (grant them with
  `RoleBuilder.AllowAggregated(PurchaseOrder.Collections.Lines, CRUD)`). Errors are keyed `Lines[2].Quantity` / `Lines[2]`.
- Criteria: `{"collection":"Movements","op":"any","where":{..}}`, `"op":"all"` (needs `where`) and
  `"op":"count","compare":"ge","value":2` compile to EXISTS / NOT EXISTS / a scalar count with the element's read predicate and
  tenant inside the subquery (`Crit.Any/All/Count`). They are allowed in queries and server code, not in role permissions,
  `[RuleCriteria]` or `TargetCriteria`.
- `[Reference<T>(OnDelete = Restrict | SetNull | Cascade)]`, default Restrict. Restrict returns 400 and names the referencing type
  only when the caller can read it. SetNull and Cascade run through the session, so logic and permissions apply to every dependent.
  A dependent the caller may not change or delete returns 403 and rolls everything back. The foreign key gets
  `ON DELETE SET NULL (col)` / `CASCADE` as defense in depth.

The React DetailView shows one tab per collection with its count. A tab holds a nested list (sort, filter, paging, selection,
element actions); "New" prefills the parent reference and a breadcrumb leads back to the parent. Many-to-many tabs have Link and
Unlink. Aggregated collections are an inline grid inside the form, saved with it, with errors shown on the cells.

## Tree entities (hierarchies)

`[Hierarchy]` names an entity's self-reference that is its parent; the entity becomes a tree:

```csharp
[Entity(DisplayMember = nameof(Name)), Hierarchy(nameof(ParentId), MaxDepth = 6)]
public sealed partial class Location { public Guid Id { get; set; } ... [Reference<Location>] public Guid? ParentId { get; set; } }

RoleDefinition.Create("Plant", PermissionPolicy.DenyAllByDefault)          // a subtree-scoped role
    .AllowObjects(Location.EntityId, Crit.IsDescendantOf(Crit.IsCurrentUser(Location.Fields.ManagerId), orSelf: true), Read | Write)
var under = Crit.IsDescendantOf(siteId);  Crit.IsAncestorOf(id, orSelf: true);  Crit.IsChildOf(id);  Crit.IsDescendantOf("LocationId", siteId)
```

- The parent must be a nullable `Guid` `[Reference<Self>]` of the same class; `MaxDepth` is 1..64 (default 16). Violations are build
  error KEEL035. Meta and the TypeScript model carry `"hierarchy":{"parent","maxDepth"}`.
- Storage: a materialized path column `tree_path text COLLATE "C"` (`/{id hex}/…/{own id hex}/`, no extension) with the index
  `(tenant_id, tree_path)`. Session writes maintain it: an insert gets its parent's path; a move takes a per-tenant tree lock
  (`pg_advisory_xact_lock`), re-reads the tree, rejects cycles (`keel.tree.cycle`) and depth overflows (`keel.tree.depth`, counted
  with the moved subtree's height) on the parent member, and rewrites the whole subtree with one range UPDATE in the same
  transaction. Paths are not members: descendants get no audit row, live event or version change. Concurrent opposite moves never
  build a cycle (one fails with 400). `keel migrate diff` backfills paths when `[Hierarchy]` is added to an existing table. Writes
  through the raw `KeelRepository` leave paths stale; use sessions for tree entities.
- Criteria `{"op":"isDescendantOf|isAncestorOf|isChildOf","value":"<id>"|"where":{..},"orSelf":true?,"field":"<reference>"?}`:
  descendants are an index range scan, ancestors primary-key lookups. They work in queries and role object criteria (also inside
  reference joins and write re-checks, which run them in SQL). In-memory evaluation (`[RuleCriteria]`, action `TargetCriteria`)
  rejects them, and the client evaluator (Appearance) treats them as UNKNOWN.
- API: `POST /api/data/{entity}/query` with `"tree":{"parent":null|"<id>"}` returns one level of the caller's visible tree with
  `$hasChildren` per row; `GET /api/data/{entity}/{id}/ancestors` returns the breadcrumb (`{"items":[..]}`, topmost visible first);
  `GET .../lookup?excludeSubtree=<id>` is the parent picker without the node's own subtree. A move is a PATCH of the parent member.
- The UI shows tree entities as a lazily expanded tree (Tree/List switch; filters, search and grouping switch to the flat list), a
  breadcrumb of ancestors on the detail view, and a parent picker that excludes the node's subtree.

Partial trees (a role that sees only some nodes): the caller's tree is the readable nodes. A readable node whose parent is
unreadable is a root, and its parent member reads as `null` in lists, details, filters and sorts (no hidden id). `$hasChildren`
counts readable children, children of an unreadable node are empty, breadcrumbs stop below the first unreadable ancestor, and in
client criteria an unreadable anchor (`value` or `where` match) matches nothing, so tree criteria cannot probe hidden nodes.
Permission criteria and write checks use the true tree. Known limitations: when two readable nodes are separated only by hidden
nodes, `isDescendantOf` between them still holds (the relation, not the hidden nodes, is visible); the audit history of a node
shows its raw parent ids, as for every reference (deny History if that matters).

## Relations & graph

Every reference member, many-to-many collection and tree parent is already a typed relation of a knowledge graph; edges are derived
from the existing foreign keys, link tables and parent references (no graph database, nothing stored twice). Named arguments on the
existing attributes only name them:

```csharp
[ManyToMany<MachineManual>(Name = "Manuals", Relation = "documentedBy", Inverse = "documents")]
public sealed partial class Machine
{
    [Reference<Facility>(Relation = "installedIn", Inverse = "machines", RelationCaption = "Installed in", Containment = true)]
    public Guid LineId { get; set; }
    [Reference<Machine>(Relation = "feeds", Inverse = "fedBy", Transitive = true)]   // a self relation may be transitive
    public Guid? FeedsId { get; set; }
    [Reference<Facility>(Relation = "")]                                              // bookkeeping: not part of the graph
    public Guid? CostCenterId { get; set; }
}
```

- `RelationDescriptor` (`ModelRegistry.Relations`, `RelationEndsOf(entity)`): id `{SourceEntity}.{Name}`, forward end `Name` on the
  source and inverse end `InverseName` on the target (unique per entity), captions (translation keys `relation:{id}` and
  `relation:{id}.inverse`), cardinality (ManyToOne / ManyToMany), storage (Reference / Link / Tree), `Transitive`, `Containment` and
  optional semantic ids (`RelationSemantic` / `InverseSemantic`, see [Semantics & linked data](#semantics--linked-data)).
- Defaults keep every existing model a graph: a reference is named after its member (`LineId` ⇒ `line`) with the inverse named after
  the one-to-many collection over it, else the plural of the declaring class (caption *"Machine (via Line)"*); a many-to-many after
  its collection; a `[Hierarchy]` parent is `parent` / `children`, always transitive and containment (renamable with `Relation` /
  `Inverse` on the parent reference). `Relation = ""` excludes a reference or link.
- Build errors: KEEL046 invalid name (1-64 letters, digits, underscores, starting with a letter), KEEL047 a name used twice on an
  entity, KEEL048 `Transitive` on a relation that is not a self relation, KEEL049 an invalid declaration.
- Meta: `relations` per entity lists the ends the caller may **traverse** (`{"name","caption","relation","direction":"out|in",
  "entityId","many","transitive"?,"containment"?}`): both entities readable and the carrying structure readable (the source's FK
  member, or the many-to-many collection). Entities with relations get a **Relations** tab (`panel:relations`) on the default detail
  view: related objects grouped by end with counts and click-through.
- API (read-only, allowed under view-as): `POST /api/graph/neighbors` `{"entity","id","relations"?,"direction"?:"both|out|in",
  "limit"?:1..50}`, `POST /api/graph/expand` (`"depth"?:1..4` (2), `"maxNodes"?:1..500`), `POST /api/graph/path`
  (`"toEntity","toId","maxLength"?:1..6` (4), shortest path by bidirectional BFS over both directions). `relations` takes end names
  or relation ids (at most 32). Answer: `{"nodes":[{"entity","id","label","depth"}],"edges":[{"relation","from","to"}],
  "truncated":[{"entity","id","relation","omitted"}],"limitReached","found"?}`; edges point in the relation's forward direction and
  `"compact":true` shortens names for LLM clients.
- Limits: at most 500 nodes, 2000 edges, 50 neighbors per node and relation end (the rest is counted in `truncated`), depth 4, path
  length 6 and 20 s per request (503 `timeout`). An unreadable or missing seed is the same 404 as `GET {id}`; an unknown and an
  untraversable relation name are the same 400.
- MCP: `keel_neighbors`, `keel_expand`, `keel_path` (compact results, default 20 neighbors per relation and 50 nodes, at most 200),
  listed only when some relation is traversable; `keel_describe` includes the relations.
- UI: the graph explorer at `/_keel/graph/{entity}/{id}` (**Open graph explorer** in the Relations tab) draws the neighborhood with React Flow:
  relation filter, direction, depth, expand on click, a legend and a keyboard-accessible list of the nodes.

**Security per hop.** Each hop is one secured statement per frontier entity and relation end (tenant, the neighbor's read predicate,
the traversal rule above). An object the caller cannot read is absent and never traversed through: nothing reachable only through it
is returned, and labels are null when the display member is unreadable. Nothing is cached across callers. Trees are walked the same
way, so graph descendants and ancestors are **strict** (the walk stops at a hidden node), unlike the path-based `isDescendantOf`
criteria of [tree entities](#tree-entities-hierarchies), which also match readable descendants below a hidden node. Relations can
also be used in criteria ([Filtering across relations](#filtering-across-relations)) and as one-hop rollups of
[time series](#time-series-on-objects). Demo Center: features `model.relations` and `ui.graph-explorer`.

## Trend charts

`[TrendChart]` declares default charts of a telemetry entity; `[Member(Unit = "°C")]` adds units (build error KEEL038 on invalid charts):

```csharp
[Telemetry(nameof(Timestamp), OrderBy = [nameof(MachineId)])]
[TrendChart("Fleet", nameof(Temperature), SplitBy = nameof(Machine), DefaultRange = "7d")]       // avg with min–max band, top-N lines
[TrendChart("Process", nameof(Pressure), nameof(Vibration), Aggregate = TrendAggregate.Max, Envelope = false,
    Scope = nameof(MachineId), ScopeEntity = typeof(Asset))]                                    // Trends tab on the Asset detail
public sealed partial class MachineReading { ... }
```

- `POST /api/telemetry/{entity}/series` with `{"from","to","bucket":"auto|1s|5s|10s|15s|30s|1m|5m|10m|15m|30m|1h|2h|3h|6h|12h|1d",
  "points":300,"series":[{"field","fn":"avg|min|max|sum|count|last"}],"splitBy","top":8,"filter","timeZone"}` returns
  `{"bucket","bucketMs","calendar","timeZone","from","to","times":[ms],"splitBy","truncated","series":[{"key","other","count":[..],
  "values":{"Avg(Temperature)":[..]}}]}`. from/to are required (at most 366 days); `auto` picks the smallest allowed bucket giving
  at most `points` (2..5000) buckets; at most 5000 buckets, 12 series, 20 split keys and 250 000 values per response.
- Buckets are aligned to local wall-clock time in `timeZone` (IANA, default UTC); `1d` buckets are local calendar days (DST days
  are 23 / 25 h). The range read is widened to whole buckets, so the first and last bucket are complete. Every array has one entry
  per bucket: a bucket without readings is a gap (`count` 0, values `null`), never interpolated.
- Split: the `top` keys with the most readings, then one `"other":true` series for the rest (`truncated`). Tenant predicate,
  ClickHouse row policy, the role's object read criteria and the client filter (compiled like `/query`) apply before grouping, so a
  hidden object is neither a key nor part of "others". Unreadable and unknown members are the same 400. Both statements run with
  `Keel:Database:StatementTimeout` as ClickHouse `max_execution_time` (503 `timeout`).
- Telemetry object permissions (`DenyObjects` / `AllowObjects` on a telemetry entity) are supported for Read only.
- Meta: `trendCharts` per telemetry entity (trimmed: unreadable members dropped, unreadable split / scope become `null`), member
  `unit`; a readable scoped chart adds the tab `tab:Trends` with `panel:trends` to the scope entity's default detail view.
- UI: telemetry lists get a Rows / Trend switch; the trend view has range presets (15m … 30d, custom; time zone shown), brush zoom
  with reset, pan, legend toggles, the min–max band, units, visible gaps, a bucket-range tooltip, CSV export and a Live switch.
  Telemetry ingest publishes no live events: live mode re-queries the range every `telemetry.livePollSeconds` (setting, 5..300,
  default 15). `telemetry.defaultRange` (setting) overrides the charts' `DefaultRange`.

## Time series on objects

`[TimeSeries]` binds a telemetry series to an entity by reference: the readings stay in ClickHouse, the object says where they are
(source telemetry entity, value member, key member = the object id, optional tag member and value), in which unit (UCUM text,
QUDT `Semantic`), how to draw them (`Interpolation` linear / step / none) and how to aggregate them by default (build errors
KEEL057–KEEL059):

```csharp
[TimeSeries("Temperature", typeof(MachineSignal), nameof(MachineSignal.Value), Key = nameof(MachineSignal.MachineId),
    TagMember = nameof(MachineSignal.Signal), Tag = "temperature", Unit = "°C", Semantic = "quantitykind:Temperature")]
[TimeSeries("Power", typeof(MachineSignal), nameof(MachineSignal.Value), Key = nameof(MachineSignal.MachineId),
    TagMember = nameof(MachineSignal.Signal), Tag = "power", Unit = "kW", Interpolation = SeriesInterpolation.Step)]
public sealed partial class Machine { ... }

[TimeSeriesRollup("AvgTemperature", "machines", "Temperature")]   // per bucket over the related objects (one hop)
public sealed partial class Facility { ... }
```

- `POST /api/data/{entity}/{id}/series/query` takes the body of a telemetry series request with series names as `field`
  (no `splitBy` / `filter`) and answers in the same shape, plus `rollups:[{relation,objects,truncated}]`. A rollup finds the
  related objects through the graph engine (per-hop security, at most 50 objects) and reads them in one statement.
- `POST /api/series/latest` `{"entity","ids":[..200],"series"?:[..],"within"?:"15m|1h|24h|7d|30d"}` returns the newest reading
  per object and series (`{"items":[{"id","values":{"Temperature":{"value","time"}}}]}`); rollups are not supported there.
- Security is the intersection of the object (readable row: 404 for one object, absent in a batch), the series (a member of the
  entity: `DenyMembers(entity, Read, "Power")` hides it; unknown and denied are the same 400) and the source telemetry entity
  (type, members and object read rules, tenant, row policy). Statement timeouts and the series limits of `/series` apply; the
  whole request is cut off after 30 s (503 `timeout`).
- Meta: `series[]` per entity (trimmed to the readable ones), a **Series** tab (`panel:series`) on the default detail view with a
  sparkline and the latest value per series and a chart; graph explorer nodes show latest-value badges.
- List columns: a bound series name is a valid list column (`l.Column("Temperature", width: 130)`; rollups are not). The default
  list (and `Rest()`) offers every bound series as a hidden column in the column chooser; `Exclude("Vibration")` leaves one out.
  Chooser, order, widths, pinning and variants treat them like other columns, and meta trims them like the series. A cell shows the
  latest value with its unit and a status dot, the reading time in a tooltip, dimmed when older than `telemetry.staleSeconds`
  (setting, 10..604800, default 300); `—` when there is no reading in 24 h or the object is not readable. Only the rendered rows
  are read: the cells of the visible window register their ids and one `/api/series/latest` per 200 ids answers them, refreshed
  every `telemetry.livePollSeconds` (telemetry ingest publishes no live events). The columns are not sortable, filterable,
  groupable, exported or totalled: the values live in ClickHouse, not in the row, so the PostgreSQL list query (keyset paging,
  filters, groups, totals) cannot order or restrict by them; a server-side join per page would break keyset paging. No sparkline in
  cells (one series query per row is not cheap); the Series tab has them.
- MCP: `keel_timeseries {entity,id,series,from,to,agg}` (at most 500 points, untrusted framing); `keel_describe` lists the series.

## Runtime dashboards

Users build dashboards at runtime besides the code dashboards of modules. A dashboard is a strict `keel.dashboard/v1` JSON document
(`web/packages/keel-react/src/dashboards/model/doc.ts`): title (plain or per language), time range, variables, widgets keyed by id with
their queries, field config and free-form options, a 24-column grid layout, links and kiosk settings. Dashboards hold queries, never data.
`Keel:Dashboards:Enabled` (true, needs PostgreSQL) switches the API on.

### Storage and sharing

`keel.dashboard` (document as `jsonb`, ≤ 128 KiB; parsed documents ≤ 64 KiB, ≤ 200 widgets) and `keel.dashboard_version` (the last 100
versions) are tenant tables with row-level security: personal dashboards are visible to their owner only, `roles` ones to the view and
edit roles (`app.roles`), `tenant` ones to everybody of the tenant, and organization-settings editors see every shared one (never a
personal one). Existing hosts add the tables with `keel migrate diff dashboards`.

| Endpoint | Effect |
|---|---|
| `GET /api/dashboards` | Visible runtime dashboards plus code dashboards (`kind: code`), with `canCreate` / `canShare` |
| `POST /api/dashboards` | Create (`{doc, sharing?, message?}`); 201 with `ETag: "version"` |
| `GET/PUT/DELETE /api/dashboards/{id}` | Read, replace (`If-Match` ⇒ 409 when stale), delete with history |
| `GET /api/dashboards/{id}/versions[/{v}]`, `POST …/restore/{v}` | History; restore appends a copy as a new version |
| `POST /api/dashboards/{id}/duplicate`, `POST /api/dashboards/from-code/{Module.Name}` | Personal copies |

- **Capabilities**: `Keel.$dashboards` builds (everyone unless `Keel:Dashboards:RequireCapability`; `DenyDashboards()` removes it),
  `Keel.$dashboards.share` (or organization settings) shares beyond personal. Only the owner or an organization-settings editor changes
  sharing; edit roles may change the document.
- **Validation as the author**: on save every entity, member, aggregate, series and criteria must be readable by the author (errors by
  JSON path, e.g. `$.doc.elements.w1.queries[0].entity`); unknown properties are errors, `options` are any object ≤ 16 KiB.
- **Trim as the viewer**: widgets the viewer cannot read come back as `{"type"}` stubs listed in `hiddenElements`; an editor's save keeps
  the stored versions of the widgets they cannot see, and duplicates drop them. Every widget query runs as the viewer (below).
- **Limits and audit**: `MaxPerUser` (200) personal and `MaxShared` (1000) shared dashboards per tenant; writes are refused under
  view-as and audited as `Keel.Dashboard`. MCP: `keel_dashboards` (`list`, `get`; `create` / `update` with `Keel:Mcp:AllowWrites`).
- **Start page and reports**: `ui.startPage` also accepts `dash-{uuid without dashes}` (the settings page offers the visible runtime
  dashboards); a `dashboard` schedule source may name a runtime dashboard uuid — its visible `stat` widgets are snapshotted as the reader
  (variables at their defaults, values with the widget's decimals and unit).

### Queries

`POST /api/dashboards/query` runs the widget queries of a runtime dashboard (up to 64 per call, body ≤ 512 KiB) **as the viewer**:
each query goes through the regular API handler in process (`entity` → `/api/data/{entity}/query` rows, groups or totals;
`telemetry` → `/api/telemetry/{entity}/series`; `latest` → `/api/series/latest`; `objectSeries` → `/api/data/{entity}/{id}/series/query`;
`alarms` → `/api/alarms`), with the caller's principal, locale, zone and view-as headers, so a dashboard never reads more than the
viewer could through those APIs. Contract: `web/packages/keel-react/src/dashboards/model/wire.ts` (`DashboardQueryRequest`, `QueryResult`,
`DataFrame`) and `doc.ts` (`WidgetQuery`).

```json
{"time":{"from":"now-6h","zone":"business"},"variables":{"line":["0195…"]},"context":{"entity":"Demo.Machine","id":"0195…"},
 "queries":[{"widget":"w1","width":640,"query":{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal",
   "series":[{"field":"Value","fn":"avg"}],"splitBy":"Signal","filter":{"field":"MachineId","op":"eq","param":"this"}}}]}
```

- **Time**: `now`, `now-15m` (units `s m h` exact, `d w M y` in local wall time of the zone), ISO instants / local dates, or a period
  token (`today`, `yesterday`, `thisWeek` … `lastYear`, `thisShift`, `lastShift`, `productionDay`, `lastProductionDay`; as `from`
  without `to` the whole period) cut like the criteria `inPeriod` (`PeriodRange`). Zone: `business` (default: the context object's
  zone and calendar, else the organization's), `viewer`, `tenant`, `utc` or an IANA id; a widget may override the range. The answer
  echoes the resolved `{from,to,zone}`. Series buckets are chosen for ≈ `width` points (≤ 5000); rows `take` ≤ 1000.
- **Variables**: a criteria comparison `{"field","op","param":"x"}` takes the values of variable `x` (`this` = the context object):
  `in` the list, other operators the first value, no value matches nothing, `["$__all"]` removes the condition. Values compared with
  a reference member or the key, and `ids` / `id` variables of latest / object-series / alarm queries, keep only objects the viewer can
  read (others are dropped silently).
- **Isolation**: every query has its own status — `ok` with a column `frame` (time in epoch ms, translated captions, units, entity /
  member for drill-down; `previous` totals for `compare`), `forbidden` without any detail (unknown entity, denied type and unreadable
  object look the same), or `error` with the regular API's code and message. One failing query never fails the batch. Queries run
  4 at a time, 10 s each, 30 s per request; identical API calls of one batch run once. There is no server-side result cache: ranges
  are resolved to the millisecond and rows can depend on the viewer, so a shared cache would rarely hit or would need per-user keys.

### Expressions and transformations

Widgets compute over their query results in the browser, after the live merge, so derived values stream with their inputs. Nothing
here reaches the database: the server checks the syntax on save and never executes it, and every operand was already read as the viewer.

- **Expression queries** (`{"ref":"C","source":"expression","expression":"$B / $A * 100","name":"Scrap %","unit":"percent"}`):
  `$A` is every numeric field of query A, `$A.count` / `$A["Sum(Total)"]` one of them. Operands pair by series (the split key, else
  the field name; a single series applies to all) and by index: the time for series, the category / id for groups and latest values
  (inner join). Reducers (`avg`, `sum`, `min`, `max`, `count`, `first`, `last`, `median`) turn each series into one value, e.g.
  `sum($Good) / sum($Total)`. The operand queries are usually hidden; an expression may use other expressions (no cycles).
- **Transformations** (`"transformations":[…]` on the widget, ≤ 20, applied in order): `calculateField` (a row expression such as
  `Price * Quantity` or `[Sum(Total)] / sum([Sum(Total)]) * 100`), `filterRows`, `organize` (hide, rename, order), `sortBy`, `limit`,
  `groupBy`, `join` (all frames on a field, by default the time), `reduce` (series to rows of last / min / max / mean …) and `pivot`
  (row × column matrix). A step that fails is skipped and flagged on the widget; the panel editor shows each step's input and output.
- **Language**: numbers, strings, `true` / `false` / `null`, `+ - * / % ^`, comparisons, `and` / `or` / `not`, and the functions
  `abs round floor ceil sqrt pow log log10 exp clamp if coalesce isnull`, the reducers above, and `delta rate cumsum movingavg` over
  series. Arithmetic with `null` gives `null`, and so does division by zero. The grammar and its error codes live in
  `web/packages/keel-react/src/dashboards/expr/index.ts`. The browser and the server parse it identically; both run the shared vectors
  in `web/packages/keel-react/tests/fixtures/dashboard-expressions.json`.

### Live telemetry

Telemetry values can stream to the browser on the same `/api/events` connection, by interest: nothing is computed for an entity
nobody watches. The `hello` event carries the stream's connection id; the client registers what it wants with
`PUT /api/live/subscriptions` `{"connection":"…","items":[{"key","entity","fields","splitBy"?,"filter"?,"ids"?,"mode":"last|window","maxHz"?}]}`
(the set replaces the previous one, `[]` clears it) and gets `{"accepted":[keys],"rejected":[{"key","reason"}]}`.

- **What can be subscribed.** A `[Telemetry]` entity with numeric `fields`, an optional `splitBy` member (fields become
  `Value|<key>`) and a criteria `filter`; or an entity with `[TimeSeries]` properties with `ids` and series names in `fields`
  (fields become `Temperature|<id>`; rollups are not live). At most 50 subscriptions per connection (`Keel:Live:MaxTelemetrySubscriptions`),
  50 fields and 200 ids each; `maxHz` defaults to 2 and is capped at 10.
- **Events.** `telemetry` `{"key","seq","t":[ms],"values":{field:[v]}}`, one point per tick per subscription: mode `last` sends the
  latest value per field, `window` adds `field.min` / `field.max` of the tick. `gap` `{"key","from":ms}` asks the client to backfill
  that subscription from history (frames were dropped because the connection's queue was full, the node was overloaded, or rows
  could not be relayed). Late or backfilled readings never enter the live tail.
- **Security.** Subscriptions are compiled as the caller, like a query: the entity and every field, split member and filter member
  must be readable (unknown and unreadable look the same), the filter is validated in user mode, object series need readable
  series and objects (only readable ids are kept). Every row is checked against the caller's row-level read predicate in memory; a
  predicate that cannot be evaluated in memory (reference paths, relations, object sets) rejects the subscription, so no value is
  ever shown on a guess. Only the stream's own user may change its subscriptions (another user's or an unknown connection is 404),
  and rows only reach subscribers of their own tenant.
- **Cost.** Ingest (`POST /api/telemetry/{entity}`) hands accepted rows to an in-process bus after the ClickHouse insert: a lookup
  when nobody listens, one bounded enqueue otherwise (`bench/RESULTS.md` §10). Coalescing, permission checks and frames run on a
  50 ms loop; overload drops rows and sends gaps instead of slowing ingest.
- **Multiple nodes.** With `Keel:Live:Transport=postgres` nodes announce which (tenant, entity) pairs they have subscribers for, and
  the ingesting node relays those rows once per second with a non-transactional `pg_notify` on `Keel:Live:TelemetryChannel`
  (payloads ≤ 7,900 bytes; larger batches become a `gap`). The `PUT` must reach the node that holds the stream (connections are per
  node; use sticky sessions, otherwise the client falls back to polling). `local` keeps everything in-process.
- **UI.** `subscribeTelemetry(subscription, handler, { onRejected })` and `useTelemetryStream` in `@keel/react` share the page's
  stream, debounce changes into one `PUT`, re-subscribe after a reconnect and emit a `gap` per subscription for every reconnect or
  server reset (from the last received time). Trend charts in live mode and latest-value columns use the stream when it is accepted
  (refresh on new readings) and poll every `telemetry.livePollSeconds` otherwise.
- **Demo Center.** `dotnet run --project samples/DemoCenter.Host` (its launch profile sets
  `Keel:Demo:TelemetrySimulator:Enabled=true`, Development only) ingests the demo machines' signals every second through the
  normal ingest path; the e2e suite runs without it.

### Building dashboards

`/_keel/dashboards` lists the runtime and code dashboards the caller may see (folders, tags, stars, search) and offers starter templates
built from the caller's model (`plant`, `machine`, `kpis`). `/_keel/d/{id}` views a dashboard, `/_keel/d/{id}/edit` and `/_keel/d/new`
edit one (`DashboardRoutes`, mounted by `createKeelRoutes`).

- **Widgets** (`dashboards/registry.ts`): `timeseries` (lines, areas, bars, stacked, live), `stat` (value, sparkline, change vs the
  previous period), `gauge`, `bargauge`, `state` (lamps), `statetimeline`, `bar` (top-N with or without "Others"), `pie`, `table`,
  `list` (a named list view, row → detail), `alarms` (acknowledge in place), `markdown`, `image`, `links` and `clock` (zone, shift and
  production day of an object). *Add widget* goes data-first: source (telemetry, object series, business data, alarms, content), entity,
  then a suggested visualization; widgets snap to a 24-column grid in collapsible sections.
- **Field config**: unit (UCUM, `percent`, `currency`, `duration`; converted per `ui.unitSystem`), decimals, min / max, thresholds
  (palette names such as `green` or `red.6`, readable in both color schemes), value mappings (value or range → text and color), color mode
  and overrides by query ref, field or series key (e.g. a `displayName` per split series). Enum values are shown with their captions.
- **Variables**: `object` (objects the viewer can read, `multi`, `includeAll`, chained with `parent` / `parentMember`), `choice` and `text`;
  filters take them as `{"field","op","param":"x"}`, text as `${x}`. A context dashboard (`context.entity`) binds one object to `this`
  (`?this={id}` in the viewer URL, else the first readable object).
- **Kiosk**: `?kiosk` (or the TV button) hides the chrome, uses TV density and the dark scheme (`kiosk` settings of the document), keeps the
  screen awake and hides the cursor when idle; Esc leaves it. The viewer keeps time range, refresh and variables in the URL.
- **History**: every save is a version (*More › Versions*: preview, restore as a new version); a stale save is a conflict (reload or save
  as a copy). The JSON of a dashboard can be exported and imported in the builder.

## Permission model

Roles (`RoleDefinition.Create(name, policy)`) combine:

| Level | API | Effect |
|---|---|---|
| Type | `.Allow/.Deny(entityId, ops)` | Read, Write, Create, Delete, Navigate per entity |
| Member | `.DenyMembers(entityId, ops, fields...)` | The column disappears from meta, queries and bodies (403 on use) |
| Object | `.AllowObjects(entityId, criteria, ops)`, `.DenyObjects(...)` | A SQL predicate per operation, e.g. `Crit.IsCurrentUser(OwnerId)` |
| Action | `.AllowAction(actionId)`, `.DenyAction(actionId)` | Who may run a server action (a deny wins; default: the entity's Read/Write) |
| State | `.AllowSetState()`, `.DenySetState()` | Direct writes to state-machine members (default: transitions only) |

The rules of all of a caller's roles are merged. A type-level deny in any role wins. A type-level allow grants every object
except those matching an object deny. Without a type-level allow, the object allows are OR-ed and the object denies are
subtracted. An administrative role allows everything. A deny hides only the objects for which its criteria are TRUE: an
object whose deny field is NULL stays visible. Telemetry entities accept type and member rules only. Object rules apply to reads, counts, groups, lookups and writes alike. A
create must land inside the caller's scope. A reference may only point at an object the caller can read, and an unreadable
target gets the same 400 as a missing one.

`GET /api/data/{entity}/{id}` returns `$canWrite` / `$canDelete` for the caller. The UI opens an object outside the caller's
write scope read-only and hides Save/Delete. `PATCH`/`DELETE` of such an object returns 404.

### Security model and known limitations

- Permission criteria (object allows/denies, insert and update scope) are evaluated over the true data. A reference path such as
  `Category.Code` reads the referenced object even when the caller cannot read it, so a deny over it still matches. Such a path is
  NULL only when the foreign key is NULL. Client criteria (filters, sort, group, projection) use the caller's view, so a reference
  the caller cannot read is NULL there. A role that grants or denies over an unreadable target therefore reveals one bit about it
  (the object is visible or not). That is what the role author wrote.
- An update must keep the object inside the caller's write and read scope, the same as a create. When Write comes only from
  member allow-lists, Create is limited to those members (plus the key). A one-to-many collection needs its inverse reference
  readable. Owner history shows aggregated-part entries only for parts the caller can read now. Deleted parts are shown only when
  the part's read predicate is unrestricted. View-as never reads more than the administrator may (a `DenyHistory` still wins).
- Development tokens (`Keel:Auth:DevSigningKey`) work only in Development, or with `Keel:Auth:AllowDevTokens=true` (test hosts).
  They are never accepted in Production, and a startup warning is logged when they are on. A telemetry `Idempotency-Key` is
  scoped to tenant, user and entity.

Known limitations (by design or not yet addressed):

- Raw `KeelRepository` / executor writes skip audit, outbox and live events. Session `QueryAsync` / `FindObjectAsync` take
  trusted criteria (server code only).
- `[Unique]` checks span the whole tenant (an existence oracle). A client-supplied key that collides gives 409. Action
  `TargetCriteria`, transition guards and `RuleCriteria` messages are one-bit oracles (log event 80). Live events reveal timing
  to criteria-scoped readers. Calculated members trust their declared `DependsOn`.
- Anyone holding the `keel_app` database credentials can forge the audit hash chain (there is no external anchoring).
  ClickHouse row policies cover SELECT only. RowBinary Decimal32 is not supported (the generator always emits 18).
  `PgBootstrap.Literal` assumes `standard_conforming_strings=on`.
- A target read predicate that itself contains a reference path cannot be compiled into a client join (500). Avoid such roles.
- There is no rate limiting (put a gateway in front), except per-node import and bulk limits (one run per user, `Keel:Import:MaxConcurrent` /
  `Keel:Bulk:MaxConcurrent` in all, previews per job, pending jobs per user; 429 with `Retry-After`). Base `appsettings.json` allows CORS localhost origins. DemoCenter issues
  anonymous persona tokens and allows `AllowedHosts:*` in Development (dev data only). View-as tokens cannot be revoked (30
  minutes at most; the administrator is checked again on every request). Telemetry ingest echoes an internal validation message
  in its 400.
- Import preview runs rows in batches: logic effects across batches (e.g. a row's OnSaving reading an earlier batch's row) and
  concurrent changes are not reflected; commit re-checks everything and versions updates. A `validOnly` commit is atomic per batch
  only (a crash keeps the committed batches; the job is then "interrupted"). Preview runs OnSaving and Validate for real: logic with
  external side effects must check `ctx.IsDryRun` or move them to OnSaved / outbox handlers (which never run in preview).

## Themes and branding

**Themes.** Wrap the app in `KeelThemeProvider` (from `@keel/react`) instead of `MantineProvider`; it takes the same `theme`,
`defaultColorScheme` and `colorSchemeManager`, and apps that keep a plain `MantineProvider` work unchanged (the header then shows
the old light/dark toggle). A preset is a typed `KeelThemeSpec`: primary color (a hex color gets a generated 10-shade palette whose
filled shades carry white text at WCAG AA), radius, font from an allow-list, scale, font sizes, spacing, control size, grid density,
shell header/navbar size, forced color scheme, `--keel-*` CSS variables per scheme and Mantine component defaults. Built in:
`default` (the app's own theme), `industrial-dark`, `compact`, `touch` and `fluent`; `registerThemePreset(spec)` or the provider's `presets`
prop add more. The header's theme menu picks a preset and the color scheme; both are stored in the browser (`keel.theme`,
`keel-color-scheme`), not on the server. `keel.css` documents the `--keel-*` variables it reads (grid lines and headers, focus ring,
navigation). `tests/theme.test.ts` composes every preset and computes WCAG contrast for body, dimmed, link, filled, light and
default button text, also with 162 tenant primary colors.

**Full presets and Fluent 2.** Beyond tokens a preset may carry its own `fontFamily`, `headings`, `lineHeights`, `radii`, `shadows`,
extra `colors` (palettes), `vars` for any CSS variable (`--mantine-*` too, per scheme, or a function of the composed theme),
`components` (Mantine `defaultProps`, `classNames`, `styles`, `vars`), a raw `mantine` override and a `stylesheet`. While a preset
is active `KeelThemeProvider` sets `data-keel-theme="<id>"` on `<html>` and injects its stylesheet wrapped in
`@scope ([data-keel-theme='<id>']) to ([data-keel-theme]:not(...))`; switching presets removes the attribute value and the style
element (reference counted, so a `ThemePreview` of the preset keeps it while shown). Precedence, later wins: app base theme <
preset tokens < preset `components` < preset `mantine` < tenant branding tokens the preset accepts (`brandable`, all by default).
The built-in `fluent` preset is Microsoft Fluent 2 (web): the `webLightTheme` / `webDarkTheme` tokens of `@fluentui/tokens`
1.0.0-alpha.25 (MIT; transcribed in `src/theme/fluent/tokens.ts`, no runtime dependency) as `--fluent-*` variables, Fluent's type
ramp (Body1 14/20 for text and controls, Caption1 12/16 for secondary text, Subtitle/Title for headings), Segoe UI Variable with
system fallbacks (no font is bundled), 24 / 32 / 40 px controls with medium everywhere (a view's hard-coded `size="xs"` renders at
32 px / 14 px under Fluent and unchanged under the other presets), 2 / 4 / 6 / 8 px radii, shadow2–64 elevation and Fluent's
anatomy and states (accessible bottom stroke and brand underline on inputs, underline tab indicator, nav pill, 2 px focus stroke,
message bars, toasts, dialogs, data grid). A tenant primary color re-hues Fluent's 16-step brand ramp at the same luminance per
step; a tenant radius changes the default radius; a tenant font replaces the family but keeps the ramp. The dev-only component
gallery (`npm run dev:demo`, then `/gallery/controls`, `/gallery/Inventory.Product`, `/gallery/dialog`; `?preset=fluent&scheme=dark`)
renders the shell, list, detail and every Mantine control over a fake API, without a server, for comparing presets.

**Tenant branding.** Per tenant: app name, primary color (`#rrggbb`), radius, font, default preset, light and dark logo and favicon.
`GET /api/branding` returns the caller's tenant branding (`private, no-cache`, an ETag bound to the tenant, 304 on `If-None-Match`)
plus `canEdit`; `PUT` and `DELETE` (reset) change it (`If-Match: "version"` gives 409 on a lost update); `PUT|DELETE /api/branding/assets/{logoLight|logoDark|favicon}`
take the raw bytes of a PNG, JPEG or WebP image (sniffed from the bytes; SVG, GIF and anything else are 400 `keel.branding.image`,
too large is 413) and `GET` serves it with `nosniff`, a `sandbox` CSP and `Cross-Origin-Resource-Policy: same-origin`. Only tokens
from allow-lists are accepted (no CSS, no URLs), validated on the server with translated field errors. Administrators may change
branding, other roles only with `AllowBranding()` (`DenyBranding()` wins); everyone else reads it. Changes are written through the
commit path and audited as `Keel.Branding` in the tenant's audit log; view-as sessions are read-only. Storage: the system tables
`keel.tenant_branding` and `keel.tenant_branding_asset` (tenant-scoped, forced RLS, migrated with `keel migrate`; images live in the
database because they are tiny and must change atomically with the version). The administration page is `/_keel/branding`
(navigation link only for those who may edit it) with a live preview. `KeelProvider` loads the branding after sign-in and applies
logo and app name in the shell, the favicon, the document title and the tokens (with `KeelThemeProvider`); `branding={false}`
turns that off.

Branding needs the caller's tenant, so it applies **after sign-in**: the app's login screen shows the app theme and the user's
locally stored preset. The identity provider's own pages (Keycloak PKCE) are branded there, with a Keycloak login theme per realm or
client; Keel does not serve unauthenticated, tenant-guessable branding. The shell also offers the slots `shell.headerStart`,
`shell.header`, `shell.headerEnd`, `shell.navFooter` and `shell.footer`.

## View strategies and settings

**View strategies.** `ui.viewStrategy` is `single` (default: one page at a time) or `tabs`: every list and form opens in a tab
(icon, caption, a dot for unsaved changes). Inactive tabs stay mounted but hidden, so unsaved edits, filters and scroll positions
survive tab switches; the URL is the active tab, and open tabs are kept per user in `sessionStorage` (without unsaved values).
Closing a changed tab asks Save / Don't save / Cancel; the context menu closes others or all, middle click closes, `Alt+W` /
`Alt+PageDown` / `Alt+PageUp` close and switch. Beyond `ui.maxTabs` (10) the least recently used clean tab closes, never a changed
one; narrow screens get a menu. `ui.detailOpenMode` opens details as a `page` (default), in a `drawer` or `split` next to the list
(resizable; a page below 62em); the URL still identifies the object and the unsaved-changes guard covers drawer close and row switches.

**Layered settings.** A typed allow-list (`SettingDescriptor`: choice, token, int, bool; tenant and/or user scope) resolves per key:
a value the app forces (`<KeelProvider settings={{ force }}>`) → a **locked** organization value → the user's preference → the
organization default → `Keel:Settings:Defaults:{key}` → `settings.defaults` in code → built-in. Built in: `ui.theme`,
`ui.colorScheme`, `ui.viewStrategy`, `ui.detailOpenMode`, `ui.maxTabs`, `list.pageSize`, `ui.locale`; hosts add more with
`options.Settings.Register(...)`. `GET /api/settings` returns every layer, the effective value and its source (ETag, 304);
`PUT|DELETE /api/settings/user` set or reset the caller's preferences (a locked key is 400 `keel.settings.locked`); `PUT|DELETE
/api/settings/tenant` (`If-Match`, 409) are for administrators and `AllowSettings()` (`DenySettings()` wins; else 403). Invalid
keys or values are 400 per key. Tables `keel.tenant_settings` and `keel.user_settings` (tenant RLS; user rows owner-only), changes
audited as `Keel.Settings`, view-as read-only. `/_keel/settings` (header gear) shows *My preferences* (Appearance, Navigation,
Lists, Language; source and lock per field) and *Organization defaults* (`?tab=org`, lock toggles); changes apply at once. Theme
preset and color scheme are user settings (the browser's earlier choice moves over once); without a server layer the UI keeps
choices on the device.

## Time zones and locales

Every request resolves a **viewer zone**, a **formatting locale** and a **first day of the week** (`KeelCall.ViewerZone` /
`FormatLocale` / `WeekStart`). `/api/meta` reports them with their sources. A value the organization **locks** beats the user's
setting, the zone claim and the device.

| Value | Precedence (first wins) | Meta |
|---|---|---|
| Viewer zone | user `time.zone` → token `zoneinfo` claim (`Keel:I18n:TimeZoneClaim`) → device zone (`X-Keel-Time-Zone`, sent by the browser on every request; unknown values are ignored) → organization `time.zone` → `Keel:Settings:Defaults:time.zone` → `Keel:Time:DefaultZone` → UTC | `timeZone`, `timeZoneSource` (`user` `claim` `device` `tenant` `app` `install`) |
| Zone of work for a user without a browser | user `time.zone` → the user's **last device zone** → organization → app default → install default (`KeelRuntime.UserAnchorAsync`, `OpenSessionAsync`) | — |
| Formatting locale | user `ui.formatLocale` → organization → app default → `X-Keel-Format-Locale` → first `Accept-Language` tag → UI language (header and `Accept-Language` tags must name a known ISO 639 language and are reduced to language, script and region; others are ignored) | `formatLocale`, `formatLocaleSource` (`user` `tenant` `app` `header` `accept` `language`) |
| Week start | user `ui.weekStart` → organization → app default → `auto` (the formatting locale's CLDR region default) | `weekStart` (`mon` `sun` `sat`) |

- **Settings** (group `regional`): `time.zone` (kind `TimeZone`: IANA ids; Windows ids such as `W. Europe Standard Time` are
  stored as their IANA zone through an embedded CLDR `windowsZones` table, release 49), `ui.formatLocale` (kind `Locale`: BCP-47,
  validated by shape, at most 35 characters), `ui.weekStart` (`auto` `mon` `sun` `sat`). The settings are cached per user for 30 s,
  and a write clears the cache on the same node at once.
- **Last device zone**: when a request's `X-Keel-Time-Zone` differs from the stored one, the host stores it in `keel.user_device`
  (one row per user, tenant and owner row-level security; no write while it is unchanged, at most one write per user and node every
  5 minutes, never for view-as; unknown zone ids are remembered briefly so they are not probed again). Reports,
  notifications and jobs that run for a user use it, so they keep the user's local day. System sessions without a user still use
  the organization zone.
- **Anchor zone of criteria**: `today`, `@today` and relative periods are cut in the **viewer zone** for user requests, in the
  **organization zone** (with Monday weeks) for system sessions (jobs, seeds, numbering), and in an explicit zone when a request
  passes one (`"timeZone"` on `/query`, `/groups`, exports, collections and object sets; `CompareTo(member, period, timeZone)` on KPI
  tiles). An unknown zone is 400. PostgreSQL sessions always run in `UTC`, so SQL never depends on the server's zone.
- **Relative periods**: `{"field":"DueOn","op":"inPeriod","period":"thisWeek"}` and
  `{"field":"CreatedAt","op":"inPeriod","period":"lastNDays","days":30}` (`Crit.InPeriod`). The periods are `today` `yesterday`
  `tomorrow`, `thisWeek` `lastWeek` `nextWeek`, `thisMonth` `lastMonth`, `thisQuarter` `lastQuarter`, `thisYear` `lastYear`,
  `lastNDays` (includes today) and `nextNDays` (starts tomorrow), with `days` from 1 to 3660. A token is resolved for every request
  into local days `[start, end)`. It is never frozen into dates, so saved variants, dashboards and AI filters stay relative. Date
  members compare local dates. DateTime members compare the UTC instants of local midnights, so a DST week is 167 or 169 hours. The
  same rules run in SQL (PostgreSQL and ClickHouse), in the C# evaluator and in the client evaluator. The filter builder offers them
  as a period picker, and natural-language filters produce them ("this week", "geçen ay").
- **Series buckets**: `1d`, `1w` (from the caller's week start) and `1mo` are local calendar buckets. Buckets from `2h` to `12h` follow
  the local wall clock (a 6 h bucket across the spring change holds 5 h). `timeZone` and `weekStart` on a series request default to
  the caller's.
- **Exports** use the viewer zone unless `tz` is given. CSV takes `decimal=point|comma`, and the default is `comma` with
  `delimiter=semicolon`. XLSX date-times carry seconds and the zone in the column header. File names are stamped in the viewer zone.
- **Deployment**: the host keeps `InvariantGlobalization` (no ICU). Zone rules come from the OS time zone database, so the image
  needs `tzdata`. `deploy/runtime/Dockerfile` is a minimal Linux image for the AOT binary (`tzdata`, `ca-certificates`, non-root).
  At startup the host checks that `Europe/Berlin` resolves with both offsets. Without zone data it stops, unless
  `Keel:Time:RequireTimeZoneData=false`, which logs warning event 32 instead.

### Time zones and locales: in the UI

The UI language picks strings only. Numbers, dates, input patterns and the first day of the week follow the **formatting locale**,
and date-times are shown and typed in the **viewer zone**. Both resolve as `<KeelProvider formatLocale timeZone weekStart>` → the
settings `ui.formatLocale` / `time.zone` / `ui.weekStart` → `/api/meta` (`formatLocale` only when a setting chose it) → the browser's
full tag (`de-CH`). The browser's tag is skipped when the user chose another language that has a catalog. The UI language comes
last. Users without their own `time.zone` see the device's zone (the client sends it as `X-Keel-Time-Zone`). When a user's own setting
differs from the device, a one-time hint says "Your profile says X; this device is in Y" and offers "Use Y", which saves `time.zone`. Editors, the
trend and telemetry range pickers and the formatters all use one zone (`ZonedDateTimePicker`, `zonedWallToInstant` in
`i18n/zone.ts`, Intl only). A wall time inside a DST gap moves forward (02:30 → 03:30), and one inside an overlap takes the earlier
instant, as in Temporal's `compatible` mode; the editor explains both. A zone suffix shows when the viewer zone differs from the
browser's. The week start comes from `meta.weekStart`, else `Intl.Locale#getWeekInfo`, else an embedded CLDR table. dayjs picker
locales load on demand (`en` built in, `tr` bundled). Catalog texts format numbers in the formatting locale and support
`{count, plural, =0{…} one{# row} other{# rows}}` (`Intl.PluralRules` of the UI language). The client sends
`X-Keel-Format-Locale`, so imports detect decimal comma and date order from the full locale (an embedded table; hosts run
invariant). The settings page (*Region and time*) offers a searchable IANA zone list with offsets, common formats with a live
preview, and the week start. The vitest suite pins `TZ=UTC`, and CI runs it a second time under `TZ=America/Chicago LANG=de_DE.UTF-8`.

### Text: sort order, case-insensitive search, digits

- **Sort order** (`ui.sortOrder`, group `regional`: `locale` default, or `codepoint`; user ?? organization ?? app default, a locked
  organization value wins). With `locale`, text keys of list rows, lookups, group keys and exports are ordered under the PostgreSQL ICU
  collation of the caller's **formatting locale**: the most specific of `pg_collation` (`de-CH-x-icu`, then `de-x-icu`), else the root
  order `und-x-icu`; a server without ICU, or `codepoint`, keeps Unicode code point order (`"C"`: `Z` before `a`, `Ç` after `z`). The host
  reads the available names once per process (`KeelRuntime.SortCollationAsync`; an unreachable database is retried after a minute and
  sorts in code point order meanwhile, log event 147). Only `ORDER BY` changes: equality, uniqueness, filters, `in`, server logic and
  ClickHouse (telemetry text) stay in code point order. Keyset paging compares text keys under the **same** collated expression as
  `ORDER BY` (`(name COLLATE "tr-x-icu") > $c OR (name = $c AND id > $k)`); PostgreSQL's deterministic ICU collations break ties by byte
  order, so collated equality is code point equality and every row comes exactly once. A cursor is bound to its collation (a cursor
  from another sort order is 400).
- **Cost** (1M rows of one tenant, PostgreSQL 18, `bench/RESULTS.md` §9): the C-collated display index no longer serves a collated
  `ORDER BY`, so the first page of a list or lookup sorted by name goes from an index scan (0.05 ms) to a top-N sort (45–60 ms); an
  unindexed text sort costs ~25 % more than in code point order (44 vs 35 ms). For very large tables either lock `ui.sortOrder =
  codepoint` for the organization, or add an expression index in a hand-written migration, which serves the collated order again
  (0.05 ms): `CREATE INDEX ixd_product_name_tr ON inventory.product (tenant_id, (name COLLATE "tr-x-icu"), id);`.
- **Case-insensitive search** (`contains`, `startsWith`, `endsWith`, lookup search) folds both sides with one table everywhere:
  `KeelText.Fold` (Unicode simple lowercase, PostgreSQL 18 `lower(x COLLATE "pg_c_utf8")`), ClickHouse
  `lowerUTF8(replaceAll(replaceAll(x, 'İ', 'i'), 'Σ', 'σ'))` (ICU's full mapping differs only there: `İ` → `i̇`, final `ς`) and the client's
  `foldText` (conditional appearance; `toLowerCase()` would give `i̇`). So `İ` → `i`, `ı` stays, `ẞ` → `ß` but never `ss`, `Σ` → `σ`, `ǅ` →
  `ǆ`. Shared vectors (`web/packages/keel-react/tests/fixtures/fold-vectors.json`) run in C#, PostgreSQL, ClickHouse and vitest; ClickHouse
  is also compared on every code point (only the 28 uppercase letters new in Unicode 17 differ: ClickHouse's ICU lowercases them,
  PostgreSQL 18 does not know them). The ClickHouse fold costs ~40 ms per 10M strings scanned against ~5 ms for `ILIKE`.
- **Digits**: typed dates accept Arabic-Indic, Persian, Devanagari, Thai, fullwidth and other decimal digits (`normalizeDigits`), e.g.
  `١٥/٠٣/٢٠٢٦`. The calendar stays Gregorian.
### Currencies and units

Money and measured values are stored unchanged; only their display follows the reader.

```csharp
[Required, StringLength(3)] public string CurrencyCode { get; set; } = "EUR";
[Currency(nameof(CurrencyCode))] public decimal Amount { get; set; }               // each row in its own currency
[Member(Format = "currency")] public decimal Fee { get; set; }                     // the organization's money.currency
[Member(Unit = "°C", Ucum = "Cel", ConvertUnits = true)] public double Temp { get; set; } // °F for imperial users
```

- **Currency**: `[Member(Format = "currency:EUR")]` is fixed; `Format = "currency"` uses the row's code (`[Currency(nameof(X))]`, a
  string member of the same entity; implies the format) or, without one, the organization setting `money.currency` (ISO 4217 choices,
  organization scope). An empty or unknown code, or a row currency shown without its row (a footer sum over mixed currencies), is a
  plain number. Lists, read-only fields and the number editor (sign follows the form's current code) format with the browser's Intl
  data; `/api/meta` reports `currencyMember`. A hidden code member is still fetched with a shown amount. Exports write plain numbers.
  Generator errors: KEEL078 (the code member is missing or not a string), KEEL079 (`[Currency]` on a non-numeric member, or with
  `Unit`, `percent` or a fixed code).
- **Unit symbols** are looked up as the catalog key `unit:{symbol}` (e.g. `"unit:pcs": "adet"`), else shown as declared.
- **Unit system** (setting `ui.unitSystem`: `metric` default, `imperial`): members that opt in with `ConvertUnits = true` are shown
  converted (display only: lists, detail read-only text; editors, filters, exports and stored values keep the declared unit). The
  embedded table converts UCUM `mm` `cm` → in, `m` → ft, `km` → mi, `g` → oz, `kg` → lb, `Cel` → °F, `bar` `mbar` `kPa` `Pa` → psi,
  `L` → gal, `mL` → fl oz, `m3` → ft³, `L/min` → gal/min, `m3/h` → ft³/min (exact definitions). Another `Ucum` is KEEL080.

## Business time zones and work calendars

A plant in Chicago closes its day at Chicago midnight (or at its 06:00 shift change), whoever looks at it. Keel separates the
**viewer zone** (display, see above) from the **business zone** of an object: the zone in which its days, weeks, production days and
shifts are cut.

```csharp
[Entity] public partial class Site
{
    public Guid Id { get; set; }
    [TimeZone, StringLength(64)] public string? TimeZone { get; set; }      // IANA id, validated and normalized on write
    [WorkCalendar, StringLength(64)] public string? Calendar { get; set; }  // name of a work calendar
}
[Entity] public partial class Line { public Guid Id { get; set; } [Reference<Site>(Containment = true)] public Guid SiteId { get; set; } }
[Entity, BusinessZone("Owner.TimeZone")] public partial class Asset { /* [Reference<Site>] public Guid OwnerId */ }
[Telemetry(nameof(At)), BusinessZone(Scope = nameof(LineId), ScopeEntity = typeof(Line))] public partial class Reading { /* .. */ }
```

- **Declaration**: an entity with one `[TimeZone]` member is its own zone; `[BusinessZone("Ref.Ref.Member")]` names a path of
  references (at most 6 hops); without the attribute the nearest entity reached through containment references wins (Line → Site);
  telemetry takes the zone of its scope object. A nullable zone on a `[Hierarchy]` entity is inherited from the nearest ancestor.
  Generator errors: KEEL071 invalid path, KEEL072 not a zone (or a telemetry scope without one), KEEL073 cycle, KEEL074 ambiguous
  (two zone members, or two zone entities at the same containment depth). `/api/meta` reports `businessZone` (`path`, `zoneEntity`,
  `zoneMember`, `source`, `inherit`, `calendar`, `scope`) only to callers who may read the whole path. A blank zone or calendar is
  stored as null (inherit).
- **Per-row anchors**: on an entity with a business zone, `today` and relative periods (`inPeriod`) are cut **per row in the row's
  zone** for `/query`, `/groups`, KPI tiles, charts, exports and object sets (`zoneMode` `business`, the default). PostgreSQL reads
  the zone through the path, one primary-key subquery per hop, tenant-bound and in user requests under each hop's read permission and
  member permissions: a site the caller cannot read yields no zone, and the row falls back to the **organization zone**, so nothing
  about the hidden site is observable. ClickHouse uses the columns stored at ingest, in user requests only when the caller may read the
  whole path (as for `/api/meta`); otherwise every row uses the organization zone and default calendar, and cross-site `productionDay` /
  `shift` series answer 400 as for telemetry without a business zone. A statement compiles at most 512 per-row branches (zones ×
  calendars, summed over its conditions; more is 400: pin a `timeZone`), and any statement over 30,000 parameters is 400 (query too
  complex). `"zoneMode":"viewer"|"tenant"|"utc"` or a pinned
  `"timeZone"` anchor the whole request in one zone (an anchored request costs the same as before; a per-row one adds the zone
  lookup for candidate rows, see `bench/RESULTS.md` §8). Weeks of per-row periods start on Monday. In-memory evaluators (client,
  C# logic) use the anchor zone.
- **Work calendars** (`keel.work_calendar`, per tenant): `{"productionDayStart":"06:00","shifts":[{"name":"Night","start":"22:00",
  "end":"06:00","days":["mon",..]}],"holidays":[{"date":"2026-12-25","name":"Christmas","yearly":true}]}`. Wall times are in the
  object's zone. A production day is `[d + start, d+1 + start)`; a shift belongs to the production day of its start, so a night shift
  crossing midnight stays one shift, and is 7 h or 9 h long across DST changes (instants, not wall-clock arithmetic). A wall time in a
  DST gap moves forward to the next valid time, an ambiguous one takes the earlier instant. Holidays have no shifts (the night shift
  of the day before still runs into them). An object's calendar is the nearest `[WorkCalendar]` member along its path, else the
  organization's calendar named `Default`, else none (production day = local day). New periods: `thisShift`, `lastShift`,
  `productionDay`, `lastProductionDay`.
- **APIs**: `GET /api/calendars`, `GET /api/calendars/{name}` (every user), `POST` / `PUT /api/calendars/{id}` / `DELETE` with
  `If-Match` (callers who may edit organization settings; audited, 409 when stale). `GET|POST /api/data/{entity}/{id}/business-time`
  answers `now`, `productionDate`, `shiftAt`, `shiftsBetween` (at most 62 days) and `isWorkingDay` (instants and dates in the years
  1900–2200, else 400) with `timeZone`, `zoneSource`
  (`object` or `tenant`) and `calendar`. The MCP tool `keel_calendar` runs the same endpoint. In C#, `KeelRuntime.BusinessTime`
  (`ResolveAsync`, `ProductionDateAsync`, `ShiftAtAsync`, `ShiftsBetweenAsync`, `IsWorkingDayAsync`) and `BusinessClock` for the
  arithmetic.
- **Telemetry**: ingest stores `business_zone`, `work_calendar`, `production_date` (Date32) and `shift` per row, from the scope
  object's zone and calendar at that moment (history stays frozen when a site changes zone). Rows written before (or by writers that do
  not derive) have `production_date` NULL; `keel telemetry derive [--entity <id>] (--tenant <id> | --all-tenants) [--rederive]
  [--from <iso>] [--to <iso>]` fills them (idempotent, ClickHouse admin user, mutations of at most 1,000 objects per 92-day window);
  `--rederive` recomputes after a calendar change. Series take `bucket` `productionDay` and `shift`: cross-site series group by the
  stored columns (each site its own day, `timeZone: null` and `dates` / `shifts` in the result); one object's series, or a pinned
  `timeZone`, use that clock's instant grid. `zoneMode` defaults to `business` for one object, `tenant` for cross-object telemetry
  with a zone, `viewer` otherwise. Dashboards: `.Trend(.., bucket: "shift")`.
- **Alarms**: `[Alarm(.., Calendar = AlarmCalendar.WorkingTime, Shifts = ["Early","Late"])]` raises only during (those) shifts of
  the scope object's calendar; outside, the condition leaves the scope inactive. Alarm list items carry the scope's `timeZone`.
- **UI**: the editor of a `[TimeZone]` member is the zone picker, `[WorkCalendar]` a calendar picker; *Settings → Work calendars*
  (`/_keel/calendars`) edits calendars; trends and dashboards offer *Plant time / My time / UTC* and show the zone when it differs
  from the viewer's.
- **Operations**: the per-tenant set of zones and calendars in use is cached for 30 s, an object's resolved zone and calendar for
  60 s (a calendar or zone write clears both on the node). PostgreSQL's JIT inflates per-row plans (`bench/RESULTS.md` §8), so
  `keel bootstrap-roles` sets `jit = off` for `keel_app` and `keel_dispatcher` in the Keel database (`Keel:Postgres:Jit=on` keeps the
  server default).

## Users, roles and tenants

**Directory.** Every authenticated API call records the caller in `keel.users` (tenant RLS) from the validated token only: id, name,
`email` claim, the token's roles, first and last seen (written at first sight, on a changed identity, else every `TouchSeconds`);
the tenant lands in `keel.tenants`. A **deactivated** user gets 403 `keel.users.deactivated` on every call despite a valid token,
and every user of a **suspended** tenant 403 `keel.tenants.suspended` (per-node cache of `CacheSeconds`; the node that made the
change applies it at once, other nodes within that time; an open `/api/events` stream keeps its roles until it reconnects).
**Roles** stay defined in code; `.Assignable()` lets user administrators assign one in the database. `Keel:Users:RoleSource` picks
the effective roles: `token` (default; assignments are refused with 409 `keel.users.roleSource`), `database` or `union`. User
administrators are administrative roles and `AllowUserAdmin()` (`DenyUserAdmin()` wins). Guards: nobody changes their own roles
or status (`keel.users.self`); only `Assignable()` roles (`keel.users.notAssignable`); administrative roles only by administrators,
and a non-administrator grants or removes only roles it holds and never changes an administrator (`keel.users.escalation`,
`keel.users.protected`); the tenant keeps one active administrator (409 `keel.users.lastAdministrator`, tenant row locked).
Changes take `If-Match`, a reason, and are audited as `Keel.User`. Endpoints: `GET /api/me` (own roles and their source),
`GET /api/users` (search, status, paging; emails for user administrators only), `GET /api/users/{id}` (with assignable roles and
why one cannot be changed), `PUT /api/users/{id}/roles`, `POST /api/users/{id}/deactivate|activate`, `GET /api/users/{id}/history`
and `GET /api/users/lookup?search=|ids=` (every user of the tenant: id, name, active; never emails or other tenants). View-as
allows only `me` and the lookup. **User references**: `[UserReference]` on a `Guid` member (KEEL039 otherwise) shows names in
grids, forms and history and edits with the tenant's users. **Operator**: a token role named by `Keel:Users:OperatorRole` (never a
code-defined or database role) reaches `GET /api/tenants` and `PATCH /api/tenants/{id}` (rename, suspend; audited as `Keel.Tenant`
in that tenant); everybody else gets 404. Creating or deleting tenants (identity-provider provisioning) is not part of Keel yet.
UI: `/_keel/users` (nav entry for user administrators), `/_keel/account`, `/_keel/tenants` (operators).

## Operations

- `GET /health`: liveness. `GET /health/ready`: readiness, which compares the PostgreSQL schema with the compiled model.
  It returns `{"status":"ok"}` (200), `schema-mismatch` (503, the missing tables/columns are logged) or `unavailable` (503).
  A failed check is retried at most every 30 s, so applying the migration makes the host ready without a restart.
- Telemetry ingest (`POST /api/telemetry/{entity}`) accepts only times inside a server window: no later than now + skew, and no
  earlier than now − max age (default: the entity's TTL, else 400 days). It also accepts at most 24 distinct months per request,
  because every month is a ClickHouse partition.
- Text containing NUL or unpaired UTF-16 surrogates is rejected with 400 in criteria, lookups and bodies.
- Observability: `ActivitySource("Keel")` and `Meter("Keel")` (`Keel.Runtime.Diagnostics.KeelInstrumentation`) need no package in
  the framework; hosts export them (`AddSource("Keel")`, `AddMeter("Keel")`). Problem responses carry the request's W3C `traceId`,
  which the UI shows under the error.

- Audit trail: `[Audited]` entities write `keel.audit_log` rows (append-only for `keel_app`, per-tenant SHA-256 hash chain) in the
  commit transaction; `GET /api/data/{entity}/{id}/history` returns them trimmed to the caller's permissions (the History tab).
  `keel audit verify --tenant <id> | --all-tenants` checks the chains (exit 2 when broken); `keel audit partitions --ahead 3` creates
  monthly partitions ahead of time and moves rows of a month that already landed in the default partition. `keel migrate apply`
  ensures the current and next month; with `ConnectionStrings:KeelOwner` the host keeps `Keel:Audit:PartitionsAhead` (2) months
  ahead every 12 h (otherwise warning event 44).
- Transactional outbox: `services.AddKeelEventHandler(sp => new MyHandler(...))` (`IKeelEventHandler`, topics `entity.changed[/Entity]`,
  `audit`); delivery is at least once with backoff and dead-lettering. `keel outbox list [--dead] | retry <id> | retry --consumer <name>
  | purge --consumer <name>`.
- Export: `POST /api/data/{entity}/export?format=csv|xlsx` with the list's filter/sort/select (the toolbar's Export menu); same
  permissions as `/query`, `[Sensitive]` members never exported, spreadsheet formulas neutralised, `DenyExport(entityId)` per role.
- Import: `POST /api/data/{entity}/import` (raw CSV / XLSX body, `X-File-Name`) stores the file as a job of the caller (tenant + user;
  others get 404) and returns an inspection (headers, samples, suggested mapping by member name and caption in every locale, the
  caller's importable members); `POST /api/imports/{id}/inspect` changes sheet / header row / encoding / delimiter, `GET
  /api/data/{entity}/import/template?format=xlsx|csv` gives an empty template. `POST /api/imports/{id}/preview` (mapping body,
  `text/event-stream`) runs every row through the save pipeline (`KeelSession.FlushAsync` per row in a `DryRun` session: permissions,
  annotations, `[Unique]`, `RuleCriteria`, logic hooks; rolled back); `GET …/rows` and `GET …/errors` (the error rows as a file to
  fix) read the result. `POST /api/imports/{id}/commit` (`{"mode":"validOnly|allOrNothing","hash"}`, the preview's hash) writes the
  same way with audit (reason "Import: {file}"), outbox and live events, plus one `Keel.Import` audit row. Rows match existing
  objects by the key or `[ImportKey(member)]` (a single-member `[Unique]`, KEEL034); references resolve by display member, import
  key or id, only to rows the caller can read. Import needs Read plus Create or Write; `DenyImport(entityId)` per role and
  `[Importable(false)]` on an entity or member opt out; read-only, auto-numbered, state, file and owned members are never mapped.
  Files are parsed without reflection or external packages (XLSX hardening: no DTD, zip-bomb, entry and ratio limits). Jobs expire
  after `Keel:Import:TtlMinutes` (outbox consumer `keel.import.cleanup` deletes them).
- Bulk edit: `POST /api/data/{entity}/bulk` with `{"ids":[...]}` (or `"items":[{"id","version"}]`, or `"all":true` plus the
  list's `filter`, re-evaluated server-side under the read criteria and capped), `"set":{member:value|null}` or `"delete":true`,
  `"mode":"allOrNothing|validOnly"` (default all or nothing), `"dryRun"` and `"reason"`. It is N PATCHes (or DELETEs) in one
  `KeelSession`, one savepoint per row: member write masks (403 like a PATCH), object write criteria (row `forbidden`), unreadable
  and missing ids alike (`notFound`), validation, logic hooks, audit with the reason, outbox and live events, plus one `Keel.Bulk`
  audit row. A row whose `version` no longer matches is `stale` (no version: last writer wins, like PATCH without `If-Match`).
  All or nothing rolls back when any attempted row fails or is stale; forbidden / not found rows are only reported. Key,
  read-only, auto-numbered, state, file and JSON members are not bulk-editable (400 `bulk.notEligible`, 403 for state members).
  Meta: `operations.bulkEdit` / `bulkDelete`, member `bulkEdit`; `DenyBulkEdit(entityId)` per role (`{entity}.$bulk`), view-as
  and telemetry entities have none. The list toolbar shows "N selected" and "Edit selected" with a dialog (members, value or
  clear, reason, mode, preview).
- i18n: a module ships `i18n/{locale}.json` (`{"keelI18n":1,"messages":{"entity:Inventory.Product":"Ürün", ...}}`, keys
  `entity:` / `member:` / `enum:` / `collection:` / `action:` / `nav:` / `category:` / `view:` / `layout:` / `rule:` / `unique:` /
  `msg:{code}`), embedded by the generator (KEEL028 on bad files); hosts override with `options.AddTranslations(locale, json)`.
  The locale comes from `X-Keel-Locale`, then the `locale` claim, then `Accept-Language`, then `Keel:I18n:DefaultLocale`; `/api/meta`
  (per-locale ETag), problems (`code`, `errorCodes`) and export headers are translated after permission trimming. Captions from
  tenant/role/user view layers stay literal, or carry per-locale texts (`"caption":{"en":"Prices","tr":"Fiyatlar"}`, at most 16
  languages; `/api/meta` picks the exact tag, then the language, then `en`, then the first entry; `resolveLayerCaption` /
  `withLayerCaption` in `@keel/react` for editors). In the UI, `<KeelProvider locale timeZone>` plus the shell's language menu
  (`registerMessages` for app texts); numbers and dates are formatted in the browser for the UI locale and time zone.

- Live updates: `GET /api/events` is a server-sent event stream of the caller's tenant (`hello`, `change`, `ping`, `reset`,
  `reauth`). A `change` carries entity, op, ids (`null` = entity-wide) and versions, never values; the UI refetches through the
  secured API. Changes are delivered only to callers who can read the entity and at least one changed member; criteria-scoped
  readers get no ids. Commits send them with PostgreSQL `NOTIFY` in the commit transaction (nothing on rollback, every node hears
  it); `Keel:Live:Transport=local` keeps them in-process for a single node. The stream ends at the token's expiry (`reauth`).
  In the UI, lists and clean forms refresh by themselves, dirty forms show "changed by someone else", and the header shows a
  live dot (`<KeelProvider live={false}>` turns it off). Raw `KeelRepository` / executor writes emit nothing. Serve HTTP/2:
  browsers allow six HTTP/1.1 connections per origin and each tab holds one stream.

### Configuration keys added or relevant here

| Key | Default | Meaning |
|---|---|---|
| `Keel:Database:Directory` | `db` | Migration history directory of `keel migrate` (relative to the working directory) |
| `Keel:Database:SchemaCheck` | `warn` | `warn`: check in the background and log; `fail`: a mismatch stops the host at start; `off` |
| `Keel:Telemetry:MaxFutureSkewSeconds` | `900` | How far in the future an ingested time may be |
| `Keel:Telemetry:MaxAgeDays` | entity TTL, else 400 | How old an ingested time may be |
| `Keel:Query:CursorKey` | random per process | HMAC key of keyset cursors (base64, ≥ 32 bytes; must be shared by all instances) |
| `Keel:Query:MaxTelemetryRowRangeDays` | `31` | Maximum from/to span of telemetry row queries |
| `Keel:Auth:Authority`, `Keel:Auth:Audience` | — | JWT bearer (OIDC issuer); `Keel:Auth:DevSigningKey` enables dev tokens: Development only, elsewhere with `Keel:Auth:AllowDevTokens=true`, never in Production |
| `Keel:Database:StatementTimeout` | `30` (s) | `SET LOCAL statement_timeout` of every Keel transaction (seconds or `hh:mm:ss`, `0` = server setting); a cancelled statement is 503 with `"code":"timeout"` |
| `Keel:Audit:Mode` | `optIn` | `optIn`: `[Audited]` entities only; `all`: every regular entity (`[Audited(false)]` opts out) |
| `Keel:Audit:HistoryForReaders` | `true` | Readers of an audited entity see its history (`DenyHistory(entityId)` per role); `false`: only `AllowHistory` / administrators |
| `Keel:Audit:ReasonHeader` / `Keel:Audit:Actions` / `Keel:Audit:ClickHouse` | `X-Keel-Reason` / `true` / `false` | Change reason header (≤ 500 chars), audit action runs, copy audit rows to ClickHouse `keel_audit` via the outbox |
| `Keel:Postgres:Jit` | `off` | `keel bootstrap-roles`: `off` runs `ALTER ROLE keel_app / keel_dispatcher IN DATABASE <db> SET jit = off` (Keel's short OLTP queries lose more to JIT compilation than they gain); `on` resets them to the server's `jit` |
| `ConnectionStrings:KeelDispatcher` | — | Outbox dispatcher role `keel_dispatcher` (`keel bootstrap-roles` with `Keel:Postgres:DispatcherPassword`); absent: the dispatcher stays off, events wait in `keel.outbox` |
| `Keel:Outbox:PollMilliseconds` / `BatchSize` / `MaxAttempts` / `LeaseSeconds` | `1000` / `100` / `10` / `60` | Dispatcher polling, claim size, dead-letter threshold, claim lease |
| `Keel:Export:MaxRows` / `StatementTimeout` / `IncludeSensitive` | `50000` / `120` s / `false` | Export row limit (400 `export.tooManyRows`), export statement timeout, whether `[Sensitive]` members may be exported |
| `Keel:Import:Enabled` / `MaxBytes` / `MaxRows` / `MaxColumns` / `MaxAtomicRows` | `true` / 10 MiB / `10000` / `100` / `5000` | Import on/off (`operations.import`), upload size (413), data rows and columns per file, rows of an all-or-nothing commit |
| `Keel:Import:BatchSize` / `TtlMinutes` / `PreviewMaxAgeMinutes` / `MaxDurationSeconds` | `200` / `120` / `30` / `600` | Rows per session batch, job lifetime, how old a preview may be at commit (409 `import.previewStale`), run timeout |
| `Keel:Import:MaxPendingPerUser` / `MaxPreviewsPerImport` / `MaxConcurrent` / `MaxReferenceValues` | `5` / `20` / `4` / `5000` | Open jobs per user, previews per job, runs per node (429 with `Retry-After`), distinct reference values per file |
| `Keel:Import:MaxUncompressedBytes` / `MaxPartBytes` / `MaxZipEntries` / `MaxSharedStrings` / `MaxCellChars` | 200 MiB / 64 MiB / `1000` / `1000000` / `32767` | XLSX hardening limits (400 `import.limitExceeded`) |
| `Keel:Bulk:Enabled` / `MaxRows` / `MaxConcurrent` / `MaxDurationSeconds` | `true` / `1000` / `4` / `120` | Bulk edit on/off (`operations.bulkEdit`), rows per request (400 `bulk.tooManyRows`, also for "all matching"), runs per node (429 with `Retry-After`), run timeout |
| `Keel:Live:Enabled` / `Transport` / `Channel` | `true` / `postgres` / `keel_live` | Live updates on/off; `postgres` (NOTIFY, multi-node), `local` (in-process) or `off`; the NOTIFY channel (per database) |
| `Keel:Live:HeartbeatSeconds` / `QueueCapacity` / `MaxIdsPerEvent` | `25` / `256` / `100` | Ping interval; events queued per stream before a slow reader gets one `reset`; larger changes become entity-wide |
| `Keel:Live:MaxConnectionsPerUser` / `MaxConnections` / `MaxConnectionMinutes` | `5` / `5000` / `60` | 429 / 503 (with `Retry-After`) above the limits; streams also end at the token's expiry |
| `Keel:Live:TelemetryChannel` / `TelemetryQueueCapacity` / `MaxTelemetrySubscriptions` / `TelemetryQueuedRows` | `{Channel}_telemetry` / `64` / `50` / `100000` | Live telemetry: relay channel between nodes; frames queued per stream before a `gap`; subscriptions per connection; ingested rows waiting for fan-out per node before rows are dropped with a `gap` |
| `Keel:Numbering:TimeZone` | — | Fixed IANA zone of `[AutoNumber]` date tokens and yearly/monthly counter scopes; unset = the organization's `time.zone` (a per-tenant zone can also be set in code) |
| `Keel:Time:DefaultZone` | `UTC` | Install default zone (IANA or Windows id): viewer and organization zone when no setting or claim gives one |
| `Keel:Time:RequireTimeZoneData` | `true` | Startup self-check of the time zone database (`Europe/Berlin` with both offsets); `false` only logs warning event 32 |
| `Keel:Branding:Enabled` / `MaxImageBytes` | `true` / `262144` | Tenant branding endpoints on/off (off: 404 and no `branding` in meta); largest branding image in bytes (at most 1 MiB, also a database check) |
| `Keel:Settings:Enabled` | `true` | Layered settings endpoints on/off (off: 404, no `settings` in meta; the UI keeps choices on the device) |
| `Keel:Settings:Defaults:{key}` | — | Host default of a setting (e.g. `Keel:Settings:Defaults:ui.viewStrategy=tabs`); an unknown key or invalid value stops the host at start |
| `Keel:Users:Enabled` / `RoleSource` | `true` / `token` | User directory, deactivation and suspension checks, `/api/me|users|tenants` (off: 404); effective roles from `token`, `database` or `union` |
| `Keel:Users:OperatorRole` / `EmailClaim` | — / `email` | Token role of system operators (tenant list; must not be a code-defined role); claim recorded as the user's email |
| `Keel:Users:CacheSeconds` / `TouchSeconds` | `15` / `300` | How long a node trusts a user's cached status and roles; how often last seen is written |
| `Keel:Settings:Defaults:telemetry.defaultRange` / `telemetry.livePollSeconds` | `chart` / `15` | Trend charts: initial range (`chart` = the chart's `DefaultRange`, else `last15m` … `last30d`) and live refresh in seconds (5..300) |
| `Keel:Settings:Defaults:telemetry.staleSeconds` | `300` | Latest-value list columns of time series: age in seconds (10..604800) after which a value is dimmed as stale |
| `Keel:Database:StatementTimeout` (trend series) | `30` (s) | Also the ClickHouse `max_execution_time` of `POST /api/telemetry/{entity}/series` (503 `timeout`) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | Sample host only: OTLP export of the `Keel` ActivitySource/Meter (spans for API calls, SQL, commits, actions, ClickHouse; request/rows/ingest metrics; no parameter values) |
| `Keel:Mcp:Enabled` / `AllowWrites` / `Path` | `false` / `false` / `/mcp` | MCP server for AI assistants (see [MCP server](#mcp-server)) |
| `Keel:Mcp:MaxRows` / `MaxResponseBytes` / `CallTimeoutSeconds` | `200` / `262144` / `30` | Rows per `keel_query` / `keel_aggregate` call; larger tool results are truncated with a note; per-call time limit |
| `Keel:Mcp:RateLimit:PermitsPerMinute` / `Burst` / `AllowedOrigins` | `120` / `30` / — | Per-user token bucket (429); browser origins allowed besides the server's own (others 403) |
| `Keel:Ai:Enabled` / `Provider` / `ApiKey` (or `ANTHROPIC_API_KEY`) | `false` / `anthropic` / — | Natural-language filters (see [Natural-language filters](#natural-language-filters)); without a key the Claude provider stays off |
| `Keel:Ai:Model` / `Effort` / `Fallbacks` / `MaxTokens` | `claude-opus-5-5` / `low` / `true` / `2000` | Claude model (`claude-sonnet-5-5`, `claude-haiku-5-5` are cheaper), `output_config.effort`, server-side refusal fallbacks, answer token cap |
| `Keel:Ai:MaxTextLength` / `TimeoutSeconds` / `RateLimit:PermitsPerMinute` / `RateLimit:Burst` | `500` / `30` / `10` / `5` | Input cap (400), provider timeout (503 `ai.timeout`), per-user token bucket (429 `ai.rateLimited`) |

## Deployment

One Native AOT binary per host serves the API and runs the `keel` commands. Three targets share it:

| Artifact | Purpose |
|---|---|
| `deploy/host/Dockerfile` | Multi-stage: AOT publish (`--build-arg HOST=Sample.Host`, `DemoCenter.Host`, …) + Ubuntu 24.04 runtime (tzdata, ca-certificates, libssl, uid 10001) with the host's `db/` migration history |
| `deploy/ui/Dockerfile` | Static React app (`--build-arg APP=sample\|demo-center`), nginx-unprivileged on 8080, SPA fallback, immutable `/assets/` |
| `deploy/helm/keel` | Kubernetes chart: host, migration hook, optional UI / Ingress / HPA / bootstrap Job |
| `deploy/edge/` | systemd unit (hardened, journald), `keel.env.example`, `install.sh` |
| `deploy/runtime/Dockerfile` | The same runtime layer for an already published binary |

```bash
docker build -f deploy/host/Dockerfile --build-arg HOST=Sample.Host --build-arg KEEL_VERSION=1.2.3 -t keel-sample:1.2.3 .
docker build -f deploy/ui/Dockerfile --build-arg APP=sample --build-arg VITE_OIDC_AUTHORITY=https://sso.example.com/realms/keel -t keel-sample-ui:1.2.3 .
docker run --rm --env-file keel.env keel-sample:1.2.3 keel migrate apply     # any keel command instead of the web host
```

- Measured on linux-arm64 (`scripts/ci.sh deploy`): host image 144 MB (binary 31 MB, the rest is Ubuntu + tzdata), UI image 53 MB.
  The binary needs glibc 2.38+ (it is linked in the .NET 10 SDK image, Ubuntu 24.04): Ubuntu 24.04, Debian 13, RHEL 10.
  Multi-arch: `docker buildx build --platform linux/amd64,linux/arm64 …` (each arch compiles natively; amd64 on an arm64 machine is
  emulated and slow).
- Settings are environment variables (`Keel:Time:DefaultZone` → `Keel__Time__DefaultZone`); the image sets `Urls=http://+:8080`,
  `ASPNETCORE_ENVIRONMENT=Production`, `Keel__Files__Root=/data/files` (a volume). Production needs an `https` `Keel:Auth:Authority`.
  The root filesystem can be read-only (only `/data/files` and `/tmp` are written).
- The UI calls `/api` on its own origin by default (`VITE_KEEL_API`); `VITE_*` values are baked in at build time.
- `keel version` (also `--version`) prints the build stamp (`KEEL_VERSION` / `-p:KeelVersion`, else the assembly version + commit).

### On-prem (factory server)

Docker Compose or plain `docker run` with the image above, or the edge install below on a VM. Order for a new site: PostgreSQL
(and ClickHouse for telemetry), then `keel bootstrap-roles` once as a superuser (`ConnectionStrings:KeelAdmin`, role passwords in
`Keel:Postgres:*Password`, `Keel:Postgres:Jit`), `keel migrate apply` (owner), `keel ch apply`, then start the host(s).

### Kubernetes

```bash
helm install keel deploy/helm/keel -f my-values.yaml          # image.repository/tag, config, existingSecret, ingress, ui
helm upgrade keel deploy/helm/keel -f my-values.yaml --set image.tag=1.2.4
```

- Hooks (pre-install / pre-upgrade): the Secret (weight −30), the opt-in `bootstrap-roles` Job (pre-install only,
  `bootstrap.enabled=true`, superuser connection in `bootstrap.existingSecret`), then the migration Job: `keel migrate apply` (init
  container) and `keel ch apply`. A failed migration stops the upgrade; the old pods keep serving.
- Pods: readiness `/health/ready` (schema check), liveness and startup `/health`, non-root uid 10001, read-only root, all
  capabilities dropped, `RollingUpdate` with `maxUnavailable: 0`, PodDisruptionBudget (`minAvailable: 1`), optional HPA.
- `config` becomes a ConfigMap (env), `secrets` / `existingSecret` the connection strings and passwords (keys in env form,
  e.g. `ConnectionStrings__KeelApp`). With more than one replica set `Keel__Query__CursorKey` (shared keyset-cursor key) and give
  `files` a ReadWriteMany volume (the chart's NOTES warn about both).
- Ingress: `/api`, `/health`, `/mcp` to the host, `/` to the UI; the default ingress-nginx annotations turn proxy buffering off for
  the server-sent event stream (`/api/events`).

### Edge (single binary)

```bash
id=$(docker create --platform linux/arm64 keel-sample:1.2.3) && docker cp "$id":/app ./keel-app && docker rm "$id"
sudo deploy/edge/install.sh ./keel-app            # /opt/keel (binary, db/), /etc/keel/keel.env, /var/lib/keel/files, keel.service
sudo keel migrate apply && sudo systemctl start keel && journalctl -u keel -f
```

- Needs glibc 2.38+, `tzdata`, `ca-certificates`, `libssl3`; no .NET runtime. Install footprint 32 MB.
- Measured on linux-arm64 (container, local PostgreSQL): cold start to the first `/health` 40–85 ms; RSS 53 MB idle, 58 MB after
  300 `/health/ready` calls (a 128 MiB memory limit is ample for the probe path; size real workloads by their queries).
- Edge profile: PostgreSQL is required (local on the device or on the site network). ClickHouse is optional: without
  `Keel:ClickHouse:Endpoint` the host starts and serves everything except telemetry entities (their requests fail), so leave it
  out only when the device's modules do not use telemetry. Without `ConnectionStrings:KeelDispatcher` outbox handlers stay off.
- `/usr/local/bin/keel` runs a command with the service's settings and user. Upgrade: run `install.sh` with the new folder,
  `keel migrate apply`, `systemctl restart keel`.

### Upgrades

1. Back up (below). 2. `keel migrate pending` (owner connection) shows what will run: exit 0 up to date, 3 pending, 4 the database
is ahead of this build. 3. `keel migrate apply`: a PostgreSQL advisory lock serializes concurrent runners, every file runs in its own
transaction with its history row, a changed checksum of an applied file aborts before anything runs, and the current and next
month's audit partitions are ensured. 4. `keel ch apply`: `CREATE … IF NOT EXISTS` and `ADD COLUMN IF NOT EXISTS` only, safe to
repeat (it never changes or drops a column). 5. Re-run `keel bootstrap-roles` when the release notes say so (idempotent). 6. Roll
the hosts.

- Schema check: a host whose database lacks tables or columns of its model reports `schema-mismatch` on `/health/ready` (503) and
  rechecks every 30 s (`Keel:Database:SchemaCheck=fail` stops it instead); extra tables or columns (the database is ahead) are
  fine, so old pods stay ready after a newer migration ran.
- Rolling upgrades therefore need **expand / contract** migrations: a release only adds (nullable or defaulted columns, new
  tables, new indexes); renames and drops (`keel migrate diff --allow-destructive`) ship in a later release, after no running
  version reads the old shape. Rollback = the previous image; its migration Job is a no-op (unknown applied ids are ignored).

### Backups

```bash
pg_dump -Fc -U postgres -d keel -f keel-$(date +%F).dump        # as a superuser: FORCE RLS hides rows from keel_owner
pg_dumpall -U postgres --roles-only > roles.sql                 # roles are cluster-wide (or re-run keel bootstrap-roles)
pg_restore -U postgres -d keel_restored keel-2026-12-07.dump   # roles first; superuser, so RLS does not filter the restore
```

ClickHouse (a `backups` disk in the server config): `BACKUP DATABASE default TO Disk('backups', 'keel-2026-12-07.zip')` /
`RESTORE DATABASE default FROM Disk('backups', 'keel-2026-12-07.zip')` (or `S3(...)`). Files: copy `Keel:Files:Root` after the
PostgreSQL dump (rows point to files: a blob without a row only takes disk space, a row whose blob is missing answers 404).

### Multi-node behaviour

Every replica runs the same background services; checked for this chart:

| Service | Across nodes |
|---|---|
| Outbox dispatcher (incl. `keel.import.cleanup`, file cleanup) | Safe: claims with `FOR UPDATE SKIP LOCKED` and a lease; at-least-once, handlers must be idempotent |
| Alarm evaluator | Safe: per-rule `pg_try_advisory_xact_lock`, concurrent passes skip each other |
| Live updates | Safe with `Keel:Live:Transport=postgres` (each node LISTENs, commits NOTIFY); `local` is single-node only |
| Audit partition maintainer | Safe: `LOCK TABLE … SHARE ROW EXCLUSIVE` + existence re-check |
| Migrations (`keel migrate apply`) | Safe: session advisory lock |
| Schema check, caches (users 15 s, view layers / settings / business time 30 s) | Per node: a write invalidates the local node, others catch up within the TTL |
| Rate limits and caps (MCP, AI, import / bulk `MaxConcurrent`, live connections) | Per node: effective limits scale with the replica count |
| Keyset cursors | Need a shared `Keel:Query:CursorKey`, otherwise paging breaks across nodes |
| Files / import uploads (`Keel:Files:Root`) | Need a shared volume (ReadWriteMany) or a host `IBlobStore` |

## MCP server

With `Keel:Mcp:Enabled=true`, `MapKeel()` also serves the [Model Context Protocol](https://modelcontextprotocol.io) (Streamable HTTP,
revision 2025-06-18; stateless POST JSON-RPC, JSON or a single SSE event) at `/mcp`, so AI assistants work with the application's data
**as the calling user**: the same bearer token as the REST API (no anonymous access), the same tenant, roles, deactivation check,
permissions, validation, business logic, auto numbering, audit, outbox and live events. Each tool call runs the REST handler it mirrors
in process (`src/Keel.AspNetCore/Mcp`), so MCP cannot drift from the API; audit rows of MCP changes carry `channel = "mcp"` (shown in the
history API).

| Tool | Does | Listed when |
| --- | --- | --- |
| `keel_describe` | Entities, members (types, enums, captions in the caller's locale), references, collections, actions, state machines | always (trimmed like `/api/meta`) |
| `keel_query` / `keel_aggregate` | Rows (criteria JSON filter, sort, select, keyset cursor, ≤ `MaxRows`) / groups with aggregates | the caller can read an entity |
| `keel_get` | One object with `$version`, `$counts`, `$actions` | the caller can read an entity |
| `keel_create` / `keel_update` / `keel_delete` | Writes through the session pipeline; `version` = `If-Match` (409 `concurrency`) | `AllowWrites` and a matching permission |
| `keel_run_action` | Actions and state machine transitions (guards, reasons) | `AllowWrites` and an executable action |
| `keel_trend` | Telemetry trend series | ClickHouse configured and a readable telemetry entity |
| `keel_schedules` | `list` the caller's scheduled reports and subscriptions; `run` one now (as its owner; output goes to the notification center / e-mail) | schedules active, not under view-as; `run` needs `AllowWrites` |

Entity and action ids are enums of what the caller may use, so a role that cannot read an entity gets no tool, member or action for it;
unknown and invisible ids get the same answer. Write tools carry `destructiveHint` / `idempotentHint`. Failures are tool results with
`isError` and the REST problem (`status`, Keel `code`, localized `detail`, per-member `errors`), never stack traces. Results are wrapped
as `{"untrusted":true,"data":…}`: they are data from the database, which other users may have written, not instructions. Resources:
`keel://model` and `keel://entity/{entityId}`. Browsers must come from the server's origin or `Keel:Mcp:AllowedOrigins` (DNS-rebinding
protection). Off by default in `samples/Sample.Host`; the Demo Center enables it (with writes) in Development only:

```bash
claude mcp add --transport http keel http://localhost:5090/mcp --header "Authorization: Bearer <token>"
```

## Filtering across relations

Relations of the knowledge graph (every reference, many-to-many and tree parent, named with `[Reference<T>(Relation = "installedIn",
Inverse = "machines")]`) can be used in criteria: `{"relation":"installedIn","op":"any","where":{"field":"Name","op":"eq","value":"Line 1"}}`
keeps machines whose line is called *Line 1*, `"op":"none"` those with no such related object (no `where`: no related object at all), and
`"depth":2` also follows a transitive self relation (`Transitive = true`, trees) one more hop. `Crit.Related` / `Crit.NotRelated` build them
in C#. The end name is the one in `/api/meta` `relations` (forward or inverse end); at most two relation nodes may be nested.

- **Security per hop:** each hop is an `EXISTS` subquery (FK or link table, either direction) with the tenant and the related entity's read
  predicate inside, so an object the caller cannot read never matches `any`, is never traversed through, and is ignored by `none` (`none`
  is exactly `NOT any` over readable objects, like hidden elements of collection criteria). The end must be traversable by the caller (the
  graph rule: both entities readable and the carrying FK member / collection readable); unknown and untraversable ends fail alike.
- **Everywhere criteria go:** list queries, counts, groups and totals, exports, saved views, kanban, dashboard widgets, MCP `keel_query`
  / `keel_aggregate`, the advanced filter builder (**Add related condition**: end, any / none, a nested group on the related entity) and
  natural-language filters (*"machines installed in Line 1"*). Relation criteria are SQL-only: not allowed in role permissions (startup
  error) and not evaluated in memory (`[RuleCriteria]`, `TargetCriteria`).
- **Semantic ids:** `RelationSemantic = "schema:containedInPlace"`, `InverseSemantic = "schema:containsPlace"` give both ends IRIs; the
  Turtle export writes every traversable relation as an `owl:ObjectProperty` pair with `owl:inverseOf` (`owl:TransitiveProperty` when
  transitive) and the JSON-LD context gets one `@id` term per end.

### Object sets

An object set is a named, reusable filter stored on the server: an entity, criteria, an optional traversal of up to two relation steps
(the matched objects' related objects become the set) and a default sort. `{"inSet":"Demo.CriticalWelders"}` uses one wherever criteria
go (lists, counts, groups, exports, saved views, bulk, MCP `keel_query`), in the top-level AND / OR / NOT structure of a filter.

- **Kinds:** code sets (`v.ObjectSet("CriticalWelders", s => s.Caption(..).Where(..).Traverse("documentedBy").SortBy(..))` in an
  `EntityViews<T>`, id `{Module}.{Name}`, validated at startup, read-only, caption key `objectSet:{id}`), personal sets and sets shared
  with the organization (stored in `keel.object_set` with tenant RLS and a restrictive owner policy: a personal set is readable only in
  its owner's session; sharing needs the tenant-settings capability; view-as sees code and shared sets only). Name, entity and scope
  are fixed once saved; updates and deletes take `If-Match` (409 when stale) and are audited as `Keel.ObjectSet`.
- **Always the caller's permissions:** a set is re-validated in user mode when saved and every time it is evaluated, with the caller's
  permissions, never its creator's. A weaker caller gets fewer rows; a set it cannot evaluate (hidden member, unreadable entity or relation
  end) is reported exactly like an unknown name and is not listed. Traversal compiles to the same secured relation hops as relation criteria.
  Sets may use other sets up to three levels deep (no cycles, at most 16 per filter); a personal set never shadows a name inside a shared set.
- **REST:** `GET|POST /api/object-sets`, `GET /api/object-sets/{name}`, `PUT|DELETE /api/object-sets/{id}`, `POST /api/object-sets/{name}/rows`
  (a query body, ANDed) and `GET /api/object-sets/{name}/count`. **MCP:** `keel_object_sets`, `keel_object_set` and, with writes on,
  `keel_create_object_set`. **UI:** the list toolbar's *Object sets* menu, the filter builder's *In object set…* condition and the
  `/object-sets` management page. The natural-language filter is offered the caller's visible sets (*"machines in the 'Critical welders' set"*).
- Live subscriptions and in-memory evaluation do not accept `inSet`.

## Semantics & linked data

`[Semantic]` gives entities, members and enum values real-world ids, so the model can be read by knowledge graphs, digital twins and
asset administration shells without a mapping layer. No RDF library is involved: JSON-LD and Turtle are written directly (AOT-safe).

```csharp
[assembly: KeelVocabulary("saref", "https://saref.etsi.org/core/")]   // extra prefix, module-wide

[Entity, Semantic("schema:Product")]
public sealed partial class Product
{
    [Semantic("schema:sku", Also = ["0173-1#02-AAO676#003"])]        // a CURIE plus an ECLASS IRDI
    public string Code { get; set; } = "";
}

public enum ProductStatus { Draft, [Semantic("schema:InStock")] Active }

[Telemetry, Semantic("saref:Measurement")]
public sealed partial class MachineReading
{
    [Member(Unit = "°C", UnitIri = "unit:DEG_C", QuantityKind = "quantitykind:Temperature", Ucum = "Cel")]
    public double Temperature { get; set; }
}
```

The generator classifies each id: an absolute IRI (known scheme or `//`), a CURIE with a built-in prefix (`rdf`, `rdfs`, `xsd`, `owl`,
`sh`, `skos`, `dcterms`, `schema`, `qudt`, `unit`, `quantitykind`) or a `[KeelVocabulary]` prefix (expanded at compile time), an
ECLASS / IEC 61360 IRDI, or an OPC UA NodeId. The first IRI is the primary id; the others are kept as `skos:exactMatch` (IRIs) or
`dcterms:identifier` (IRDIs, NodeIds). Members without an IRI get a minted one, `{VocabularyIri}{Entity}.{Member}`.

| Diagnostic | Meaning |
| --- | --- |
| KEEL050 | Invalid semantic id (not an IRI, CURIE, IRDI or NodeId; whitespace or control characters) |
| KEEL051 | Unknown CURIE prefix (declare it with `[KeelVocabulary]`) |
| KEEL052 | The same id twice in one `[Semantic]`, on two members of one entity or on two values of one enum |
| KEEL053 | Invalid declaration (bad or duplicate vocabulary prefix, `[Semantic]` on an unmapped property, unit metadata on a non-numeric member, malformed UCUM) |

What the server does with it (`Keel:Semantic`):

- `/api/meta` carries `semantic` (`id`, `scheme`, `also`) on entities, members and enum values and `quantity` (`kind`, `unit`, `ucum`) on
  members, only where the caller can read them.
- `GET /api/semantic/context` is the JSON-LD 1.1 `@context` of the model, trimmed to what the caller may read (ETag, `Vary: Authorization`).
- `GET /api/data/{entity}/{id}` with `Accept: application/ld+json` answers JSON-LD: `@id` is `{BaseIri}{Entity}/{id}` with the tenant in
  the IRI, references the caller may read are links, enums are SKOS concepts with labels per language. Same security and 404s as the JSON
  GET; plain JSON stays the default.
- `keel emit jsonld-context|shacl|skos|ttl <out>` writes the context, SHACL shapes (required, lengths, ranges, `sh:in`, `sh:class`), SKOS
  concept schemes of the enums (English plus exact translations) and a Turtle schema (classes, properties, domains / ranges, QUDT units).
  External terms such as `schema:name` are referenced, never redefined.

| Key | Default | Meaning |
| --- | --- | --- |
| `Keel:Semantic:Enabled` | `true` | `false` turns off the context endpoint and `application/ld+json` |
| `Keel:Semantic:BaseIri` | `urn:keel:{tenant}:` | Instance IRIs; must contain `{tenant}` once and end with `:`, `/` or `#` |
| `Keel:Semantic:VocabularyIri` | `urn:keel:vocab:` | Namespace of minted classes, properties and concept schemes |

The SHACL shapes describe complete data; a view trimmed by member permissions can therefore miss a `sh:minCount 1` property.

## Natural-language filters

With `Keel:Ai:Enabled=true` and a Claude API key (`Keel:Ai:ApiKey` or the `ANTHROPIC_API_KEY` environment variable, read on the server
only), list toolbars show an **Ask** field (✨, also *Filter with AI…* in the command palette): the user types *"paid orders over 1000
from the last 30 days"* or *"son 30 günde ödenmiş, toplamı 1000'den büyük siparişler"*, and `POST /api/ai/filter/{entityId}`
`{"text","locale"?,"timeZone"?}` answers `{"criteria","explanation","warnings"}`. The suggestion opens in the advanced filter builder as
editable conditions with the explanation and warnings; nothing is applied until the user presses **Apply** (then it behaves like any filter
and can be saved in a view). Meta carries `"ai":{"filter":true}` while the feature is active; off ⇒ 404 and no input.

- **What is sent to the API:** the entity's caption and the fields the caller's filter builder offers — names, captions, types, operators,
  enum names and captions, reference target captions, and the relation ends the caller may traverse with the related entities' offered
  fields (bounded: 12 ends, one inner level) — in the caller's locale, today's date and time zone, and the user's text. Never rows,
  ids, other users' data or members the caller cannot read (the same trimming as `/api/meta`: a viewer without `Salary` never sends it).
- **What comes back is only a filter:** a structured-output answer (JSON schema) converted to criteria and validated like a client query in
  user mode (`CriteriaJson` limits, `FieldResolver` / `CriteriaWalker` with the caller's permissions). A field the caller cannot use, an
  operator or value that does not fit its field, or limits exceeded ⇒ 422 `ai.invalid`; no conditions ⇒ 422 `ai.noFilter`; a refusal ⇒
  422 `ai.refused`; a truncated answer ⇒ 422 `ai.tooComplex`; provider 429/529 ⇒ 503 `ai.busy` (with `Retry-After`), timeouts ⇒ 503
  `ai.timeout`, other failures ⇒ 503 `ai.unavailable`. Messages never quote the model's output or the provider's error body.
- **Prompt injection** in the text can at most produce a filter the user could have built by hand: the model output is never executed, it
  only becomes criteria checked against the caller's permissions, and the user confirms it. References can only be matched to the
  signed-in user (`@me` ⇒ `currentUserId`), not by name.
- **Cost and caching:** the instructions and the per-(entity, role set, locale) field list are two prompt-cache breakpoints; the date and
  the question come after them. Default model `claude-opus-5-5` at effort `low`; `claude-sonnet-5-5` or `claude-haiku-5-5` are cheaper
  options for this extraction task. Server-side refusal fallbacks (`fallbacks: "default"`, beta `server-side-fallback-2026-07-01`) are on
  for the models that support them (`Keel:Ai:Fallbacks=false` turns them off). Token usage is logged at debug level (counts only).
- The Claude client is a small `HttpClient` + `Utf8JsonWriter` implementation (`Keel.Runtime.Ai.AnthropicMessagesClient`), because the
  official `Anthropic` NuGet package is not Native-AOT clean (IL2026/IL3050). Hosts can register their own `IKeelAiClient`; the Demo
  Center registers an offline fake in Development (`Keel:Ai:Provider=fake`) that knows its sample sentences.

## Scheduled reports and notifications

*"Every weekday 07:00 plant time, e-mail me the export of this list"* and *"notify me when …"*. A schedule (`keel.schedule`, tenant RLS
plus an owner policy like saved variants) belongs to the user who created it and is either a **report** or a **subscription**:

| Source | Kind | Produces |
| --- | --- | --- |
| `export` | report | CSV / XLSX of a list query (entity + filter / sort / columns; a saved variant is captured as its query, an object set stays live through `inSet`) |
| `dashboard` | report | KPI snapshot of a dashboard (the reader's visible KPI widgets, with the comparison period) as a small HTML / text table |
| `alarms` | report or subscription | Digest of active alarms (`minSeverity`, optional asset scope) / alarms raised since the last check |
| `objectSet` | subscription | Rows that entered a set since the last check (evaluated on the scheduler's tick, not per write) |
| `watch` | subscription | State-machine transitions of chosen objects (or a filter) |

- **Recurrence:** `daily`, `weekdays`, `weekly` (`days`), `monthly` (`day`, clamped to the month's end), `interval` (5–1440 minutes, aligned
  on an epoch grid), `productionDay` (start of every production day of a work calendar) and `shiftEnd` (end of every / one shift). Wall
  times are kept in an explicit IANA zone (default: the owner's anchor zone; any IANA zone, such as a site's business zone, may be chosen) and use
  the framework's DST rules: a time in the gap moves forward, an ambiguous time takes the earlier instant. `POST /api/schedules/next-runs`
  previews the next five runs.
- **Runner and leader safety:** every node runs `ScheduleWorker` (`Keel:Schedules:PollSeconds`). Due schedules are claimed with
  `FOR UPDATE SKIP LOCKED`, and the next occurrence *after now* is stored in the claiming transaction, so two nodes never run one
  occurrence and a schedule missed during downtime runs **once**, not once per missed occurrence. Suspended tenants are skipped.
- **Run as the owner, with current permissions:** each run resolves the owner from the user directory *now* (roles per
  `Keel:Users:RoleSource` from the last token and the assignments, language `ui.locale`, formatting locale, e-mail) and calls the REST
  handlers in process as that user, so criteria, member masks, object sets, `DenyExport` and limits are exactly the API's. A deactivated or
  unknown owner pauses the schedule (`inactive`); an owner who lost access to the source pauses it (`forbidden`) instead of getting data;
  repeated failures (`MaxFailures`) pause it (`failures`). Reports for further **recipients** are produced per recipient with the
  *recipient's* permissions; a recipient without access is skipped. Subscriptions notify their owner only. Schedules need the user
  directory (`Keel:Users:Enabled`).
- **Delivery (one transaction per run, audited as `Keel.Schedule`):** a notification-center entry (`keel.notification`, owner policy) for
  every reader, the report file as a pending `keel.file` of that reader (downloaded through `GET /api/files/{id}`, removed by the outbox
  after `FileRetentionHours`), and one `keel.mail` outbox event per e-mail, delivered, retried and dead-lettered by the outbox dispatcher.
  Texts are rendered in the reader's language; numbers, dates and alarm texts in the reader's formatting locale and the schedule's zone
  (this also fixes alarm messages that used invariant numbers).
- **E-mail:** pluggable `IKeelMailSender`. The built-in sender uses `System.Net.Mail.SmtpClient` (part of the BCL, AOT-clean, no new
  dependency; MailKit is not used): `Keel:Mail:Host`/`Port`/`EnableSsl`/`UserName`/`Password` for SMTP, or `Keel:Mail:PickupDirectory`
  for development, where every message is written as an `.eml` file. Without `Keel:Mail:From` and one of the two, e-mail is off and
  notifications stay in-app. Users opt out with the setting `notifications.email`. Webhooks are not part of v1.
- **Permissions:** a user schedules only what they can read (the source is probed as the caller when saving). Role capability
  `Keel.$schedules` (`AllowSchedules()` / `DenySchedules()`): by default every user may schedule (`Keel:Schedules:RequireCapability=false`)
  and a deny wins; with `RequireCapability=true` only roles that allow it may. Administrators see and manage the tenant's schedules
  (`?scope=tenant`); edits stay with the owner. Writes are refused under view-as.
- **REST:** `GET /api/schedules/info`, `GET|POST /api/schedules`, `GET|PUT|DELETE /api/schedules/{id}` (`If-Match`),
  `POST /api/schedules/{id}/run|pause|resume`, `POST /api/schedules/next-runs`; `GET /api/notifications`, `POST /api/notifications/read`,
  `DELETE /api/notifications/{id}`. **MCP:** `keel_schedules`. **UI:** *Schedule…* in the export, variant, object-set and dashboard menus,
  *Notify me…* for alarms and objects, the bell, `/schedules` (*My schedules & subscriptions*) and the e-mail preference in settings.
- **Configuration** (`Keel:Schedules:*`): `Enabled` (true), `PollSeconds` (30), `BatchSize` (20), `MaxPerUser` (50), `MaxRecipients` (10),
  `MaxFileBytes` (10 MiB), `FileRetentionHours` (24), `NotificationRetentionDays` (30), `MaxFailures` (5), `RunTimeoutSeconds` (120),
  `MaxWatchRows` (500), `MaxDigestItems` (50), `RequireCapability` (false).

## Demo Center

`samples/DemoCenter.Module` + `samples/DemoCenter.Host` + `web/apps/demo-center` show every framework feature as a live, role-aware demo
next to the code that runs it (one folder and one `feature.json` per feature under `samples/DemoCenter.Module/Features/`). It is
independent of `Sample.*`: database `keel_demo`, API on :5090, UI on :5174, no Keycloak.

```bash
scripts/demo-stack.sh up          # creates keel_demo, roles, migrations, demo seed (re-runnable); `reset` drops and recreates it
ASPNETCORE_ENVIRONMENT=Development dotnet run --project samples/DemoCenter.Host   # API :5090
cd web && npm run dev:demo        # UI :5174 → http://localhost:5174
```

Feature pages pick a persona (admin, manager, clerk, rep, viewer, mixed, globex, ayse). Tokens come from
`POST /api/demo/token/{persona}`, which exists only in Development with `Keel:Auth:DevSigningKey` set and only for that fixed
persona list. Live demos run in iframes (`/embed/<persona>/<entity>`), so two personas can be compared side by side. The code
panel reads the demo sources from the repository at build time (`#region demo:<name>` markers) and highlights them with Shiki.
`tests/DemoCenter.Tests/CatalogTests` keeps the catalog in sync with the model, the files and the framework surface (gaps go to
`catalog/uncovered.json` with a reason); `npm run e2e:demo` smoke-tests and screenshots every ready feature.

## Build and test

```bash
dotnet build Keel.slnx            # TreatWarningsAsErrors, AOT/trim analyzers on
dotnet test Keel.slnx             # Testcontainers: needs Docker
cd web && npm run build && npm test
cd web/apps/sample && npx playwright test   # against the local stack (scripts/dev-stack.sh)
scripts/aot-check.sh              # Native AOT: osx-arm64, linux-arm64, linux-x64 (docker); --skip-linux / --skip-run
```

Keel is free software under the GNU Affero General Public License v3.0 only (`AGPL-3.0-only`): see [LICENSE](LICENSE).
