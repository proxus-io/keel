using Keel.Logic;
using Keel.Metadata;
using Keel.Security;

namespace Keel.Modules;

/// <summary>
/// Generated per module assembly (see <see cref="KeelModuleAttribute"/>). Composition happens at compile time:
/// the host generator instantiates every referenced manifest directly — no assembly scanning, no Assembly.Load.
/// </summary>
public abstract class KeelModuleManifest
{
    public abstract string Name { get; }
    public virtual IReadOnlyList<string> DependsOn => [];
    public abstract IReadOnlyList<EntityDescriptor> Entities { get; }
    /// <summary>Roles contributed by <see cref="KeelRolesAttribute"/> methods of this module.</summary>
    public virtual IEnumerable<RoleDefinition> Roles => [];
    /// <summary>Entity logic classes (<see cref="EntityLogic{T}"/>) of this module, created by generated code, plus
    /// <see cref="InterfaceLogic{T}"/> classes bound to each implementing entity (<see cref="BoundLogic"/>).</summary>
    public virtual IReadOnlyList<IEntityLogic> Logic => [];
    /// <summary>Server actions declared by <see cref="EntityActions{T}"/> classes of this module (and <see cref="InterfaceActions{T}"/>
    /// methods expanded per implementing entity).</summary>
    public virtual IReadOnlyList<ActionDescriptor> Actions => [];
    /// <summary>Global logic (<see cref="Logic.GlobalLogic"/>) of this module; applies to the entities of every module.</summary>
    public virtual IReadOnlyList<GlobalLogic> GlobalLogic => [];
    /// <summary>Entity-independent actions (<see cref="AppActions"/>) of this module: id <c>{Module}.App.{Method}</c>.</summary>
    public virtual IReadOnlyList<ActionDescriptor> AppActions => [];
    /// <summary>Parameters objects (<see cref="ParametersObjectAttribute"/>) of this module.</summary>
    public virtual IReadOnlyList<EntityDescriptor> ParametersObjects => [];
    /// <summary>View customizations (<see cref="Views.EntityViews{T}"/>) of this module, created by generated code.</summary>
    public virtual IReadOnlyList<Views.IEntityViews> Views => [];
    /// <summary>Dashboards (<see cref="Views.Dashboard"/>) of this module, created by generated code.</summary>
    public virtual IReadOnlyList<Views.Dashboard> Dashboards => [];
    /// <summary>State machines (<see cref="EntityStateMachine{T, TState}"/>) of this module, created by generated code.</summary>
    public virtual IReadOnlyList<IEntityStateMachine> StateMachines => [];
    /// <summary>Translations of this module (<c>i18n/{locale}.json</c>, embedded by the generator).</summary>
    public virtual IReadOnlyList<I18n.TranslationSet> Translations => [];
    /// <summary>Vocabulary prefixes of this module (<see cref="KeelVocabularyAttribute"/>), declaration order.</summary>
    public virtual IReadOnlyList<VocabularyPrefix> Vocabularies => [];
}
