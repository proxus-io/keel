using System.Collections.Frozen;
using Keel.Logic;
using Keel.Modules;

namespace Keel.Metadata;

/// <summary>Immutable registry of all entities of all modules, built once at startup from generated manifests.</summary>
public sealed partial class ModelRegistry
{
    private readonly FrozenDictionary<string, EntityDescriptor> _byId;
    private readonly FrozenDictionary<string, ActionDescriptor> _actions;
    private readonly FrozenDictionary<string, IEntityLogic[]> _logic;

    public ModelRegistry(IEnumerable<KeelModuleManifest> modules)
    {
        Modules = [.. modules];
        // "Keel" is reserved: system tables (view layers, saved views) use entity ids "Keel.*".
        if (Modules.FirstOrDefault(m => string.Equals(m.Name, ReservedModule, StringComparison.OrdinalIgnoreCase)) is { } reserved)
            throw new InvalidOperationException($"The module name '{reserved.Name}' is reserved for Keel system tables.");
        Entities = [.. Modules.SelectMany(m => m.Entities)];
        var dupes = Entities.GroupBy(e => e.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0)
            throw new InvalidOperationException($"Duplicate entity ids: {string.Join(", ", dupes)}");
        _byId = Entities.ToFrozenDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var e in Entities)
            foreach (var m in e.Members)
            {
                if (m.ReferenceEntityId is not { } target) continue;
                if (!_byId.TryGetValue(target, out var t))
                    throw new InvalidOperationException($"{m.Id} references unknown entity '{target}'.");
                // Telemetry lives in ClickHouse, which holds no copy of the PostgreSQL entity tables a reference would join.
                if (e.Kind == EntityKind.Telemetry || t.Kind != EntityKind.Entity)
                    throw new InvalidOperationException(
                        $"{m.Id} references '{target}': references are supported only between [Entity] classes, not on or to [Telemetry].");
            }

        ValidateCollections();
        _referencesTo = Entities.SelectMany(e => e.Members.Where(m => m.ReferenceEntityId is not null).Select(m => (Entity: e, Member: m)))
            .GroupBy(x => x.Member.ReferenceEntityId!, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        BuildRelations();
        ValidateSeries();

        StateMachines = BuildStateMachines();
        Actions = [.. Modules.SelectMany(m => m.Actions), .. StateMachines.SelectMany(s => s.Actions)];
        var duplicateActions = Actions.GroupBy(a => a.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicateActions.Count > 0)
            throw new InvalidOperationException($"Duplicate action ids: {string.Join(", ", duplicateActions)}");
        foreach (var action in Actions)
            if (action.IsApp || Find(action.EntityId) is not { Kind: EntityKind.Entity })
                throw new InvalidOperationException($"Action '{action.Id}' targets '{action.EntityId}', which is not an [Entity].");
        AppActions = BuildAppActions();
        _actions = Actions.Concat(AppActions).ToFrozenDictionary(a => a.Id, StringComparer.Ordinal);
        _actionGroups = Actions.Where(a => a.Group is not null).Select(a => a.Group!).ToFrozenSet(StringComparer.Ordinal);
        GlobalLogic = [.. Modules.SelectMany(m => m.GlobalLogic).OrderBy(g => g.Order).ThenBy(g => g.GetType().FullName, StringComparer.Ordinal)];
        _logic = BuildLogic();
        ParametersObjects = [.. Modules.SelectMany(m => m.ParametersObjects)];
    }

    private readonly FrozenSet<string> _actionGroups;

    /// <summary>App actions of all modules (module order); ids <c>{Module}.App.{Method}</c>, no entity.</summary>
    private List<ActionDescriptor> BuildAppActions()
    {
        var app = Modules.SelectMany(m => m.AppActions).ToList();
        foreach (var a in app)
            if (!a.IsApp || a.Selection != Selection.None || a.HasTargetCriteria || a.Transition is not null)
                throw new InvalidOperationException($"App action '{a.Id}' must have no entity, no targets and no target criteria.");
        var duplicates = app.Concat(Actions).GroupBy(a => a.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0) throw new InvalidOperationException($"Duplicate action ids: {string.Join(", ", duplicates)}");
        return app;
    }

    /// <summary>
    /// Logic per entity, in run order: global logic whose <see cref="GlobalLogic.AppliesTo"/> accepts the entity (evaluated here, once
    /// per entity: never per row), then interface logic bound to it, then its own entity logic (module order).
    /// </summary>
    private FrozenDictionary<string, IEntityLogic[]> BuildLogic()
    {
        var logic = Modules.SelectMany(m => m.Logic).ToList();
        foreach (var l in logic)
            if (Find(l.EntityId) is not { Kind: EntityKind.Entity })
                throw new InvalidOperationException($"Entity logic for '{l.EntityId}' does not target an [Entity].");
        var byEntity = logic.GroupBy(l => l.EntityId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => l is BoundLogic ? 0 : 1).ToList(), StringComparer.Ordinal);
        var result = new Dictionary<string, IEntityLogic[]>(StringComparer.Ordinal);
        foreach (var e in Entities.Where(e => e.Kind == EntityKind.Entity))
        {
            var list = new List<IEntityLogic>();
            foreach (var g in GlobalLogic)
                if (g.AppliesTo(e)) list.Add(new BoundLogic(g, e.Id));
            if (byEntity.TryGetValue(e.Id, out var own)) list.AddRange(own);
            if (list.Count > 0) result[e.Id] = [.. list];
        }
        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private readonly FrozenDictionary<string, (EntityDescriptor Entity, MemberDescriptor Member)[]> _referencesTo;
    private FrozenDictionary<string, StateMachineDescriptor[]> _machines = FrozenDictionary<string, StateMachineDescriptor[]>.Empty;

    /// <summary>Builds every module's state machines (shape errors of all machines in one exception) and rejects two machines on one member.</summary>
    private List<StateMachineDescriptor> BuildStateMachines()
    {
        var built = new List<StateMachineDescriptor>();
        var errors = new List<string>();
        foreach (var sm in Modules.SelectMany(m => m.StateMachines))
        {
            if (Find(sm.EntityId) is not { Kind: EntityKind.Entity } entity)
            {
                errors.Add($"State machine for '{sm.EntityId}' does not target an [Entity].");
                continue;
            }
            try
            {
                built.Add(sm.Build(entity));
            }
            catch (InvalidOperationException ex)
            {
                errors.Add(ex.Message);
            }
        }
        foreach (var g in built.GroupBy(s => (s.EntityId, s.MemberIndex)).Where(g => g.Count() > 1))
            errors.Add($"Member '{g.Key.EntityId}.{g.First().Member}' has {g.Count()} state machines.");
        foreach (var g in built.GroupBy(s => s.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            errors.Add($"Duplicate state machine id '{g.Key}'.");
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        _machines = built.GroupBy(s => s.EntityId, StringComparer.Ordinal).ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        return built;
    }

    /// <summary>State machines of all modules (module order).</summary>
    public IReadOnlyList<StateMachineDescriptor> StateMachines { get; }

    /// <summary>The state machines of an entity; empty when none.</summary>
    public IReadOnlyList<StateMachineDescriptor> StateMachinesOf(string entityId) => _machines.TryGetValue(entityId, out var m) ? m : [];

    /// <summary>The state machine owning member <paramref name="memberIndex"/> of the entity, or null.</summary>
    public StateMachineDescriptor? StateMachineOf(string entityId, int memberIndex)
    {
        foreach (var m in StateMachinesOf(entityId))
            if (m.MemberIndex == memberIndex) return m;
        return null;
    }

    /// <summary>Every reference member (of any entity) whose target is <paramref name="entityId"/>, in model order.</summary>
    public IReadOnlyList<(EntityDescriptor Entity, MemberDescriptor Member)> ReferencesTo(string entityId) =>
        _referencesTo.TryGetValue(entityId, out var r) ? r : [];

    /// <summary>Generated collections are validated at build time (KEEL022); this re-checks the composed model (other modules).</summary>
    private void ValidateCollections()
    {
        foreach (var e in Entities)
            foreach (var c in e.Collections)
            {
                if (e.Kind != EntityKind.Entity || Find(c.ElementEntityId) is not { Kind: EntityKind.Entity } element)
                    throw new InvalidOperationException($"Collection '{c.Id}' must connect two [Entity] classes ('{c.ElementEntityId}').");
                if (c.IsManyToMany)
                {
                    if (c.Link is null) throw new InvalidOperationException($"Many-to-many collection '{c.Id}' has no link table.");
                    continue;
                }
                if (c.InverseMember is null || element.FindMember(c.InverseMember) is not { } inverse || inverse.ReferenceEntityId != e.Id)
                    throw new InvalidOperationException($"Collection '{c.Id}': '{c.ElementEntityId}.{c.InverseMember}' is not a reference to '{e.Id}'.");
            }
    }

    /// <summary>Module name reserved for Keel system tables (<c>Keel.ModelDifference</c>, <c>Keel.ViewVariant</c>).</summary>
    public const string ReservedModule = "Keel";

    public IReadOnlyList<KeelModuleManifest> Modules { get; }
    public IReadOnlyList<EntityDescriptor> Entities { get; }

    /// <summary>Server actions of all modules (module order).</summary>
    public IReadOnlyList<ActionDescriptor> Actions { get; }
    /// <summary>App actions (<see cref="Logic.AppActions"/>) of all modules (module order); not in <see cref="Actions"/>.</summary>
    public IReadOnlyList<ActionDescriptor> AppActions { get; }
    /// <summary>Global logic of all modules in run order (<see cref="Logic.GlobalLogic.Order"/>, then full type name).</summary>
    public IReadOnlyList<GlobalLogic> GlobalLogic { get; }

    /// <summary>Whether <paramref name="id"/> is the group id (<c>{Module}.*.{Method}</c>) of some expanded interface action.</summary>
    public bool IsActionGroup(string id) => _actionGroups.Contains(id);

    /// <summary>Parameters objects of all modules (not entities: never stored, not in <see cref="Entities"/>).</summary>
    public IReadOnlyList<EntityDescriptor> ParametersObjects { get; }

    public EntityDescriptor? Find(string entityId) => _byId.TryGetValue(entityId, out var e) ? e : null;

    /// <summary>An entity action or app action by id.</summary>
    public ActionDescriptor? FindAction(string actionId) => _actions.TryGetValue(actionId, out var a) ? a : null;

    /// <summary>The actions of an entity, ordered by <see cref="ActionDescriptor.Order"/> then id.</summary>
    public IEnumerable<ActionDescriptor> ActionsOf(string entityId) =>
        Actions.Where(a => a.EntityId == entityId).OrderBy(a => a.Order).ThenBy(a => a.Id, StringComparer.Ordinal);

    /// <summary>Logic of an entity in run order (global, interface, then entity logic; see <see cref="BuildLogic"/>); empty when none.</summary>
    public IReadOnlyList<IEntityLogic> LogicOf(string entityId) => _logic.TryGetValue(entityId, out var l) ? l : [];

    public EntityDescriptor Get(string entityId) =>
        Find(entityId) ?? throw new KeyNotFoundException($"Unknown entity '{entityId}'.");
}
