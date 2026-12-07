using Keel.Data;
using Keel.Metadata;

namespace Keel.Logic;

/// <summary>Untyped hooks of logic that is not written for one entity (<see cref="GlobalLogic"/>, <see cref="InterfaceLogic{T}"/>); bound to
/// each entity it applies to by <see cref="BoundLogic"/>.</summary>
public interface IBindableLogic
{
    void Created(object obj, LogicContext context);
    ValueTask Saving(object obj, SaveContext context);
    ValueTask Saved(object obj, SaveContext context);
    ValueTask Deleting(object obj, DeleteContext context);
    void Validate(object obj, ValidateContext context);
}

/// <summary>
/// One <see cref="GlobalLogic"/> or <see cref="InterfaceLogic{T}"/> bound to one entity: the runtime treats it like that entity's
/// <see cref="EntityLogic{T}"/> (same hooks, same transaction, same trust rules). Created by the model registry (global logic, once per
/// applicable entity) or by the generated manifest (interface logic, once per implementing entity).
/// </summary>
public sealed class BoundLogic(IBindableLogic logic, string entityId) : IEntityLogic
{
    /// <summary>The bound global or interface logic instance.</summary>
    public IBindableLogic Logic { get; } = logic ?? throw new ArgumentNullException(nameof(logic));
    public string EntityId { get; } = string.IsNullOrEmpty(entityId) ? throw new ArgumentException("Entity id is required.", nameof(entityId)) : entityId;

    public void Created(object obj, LogicContext context) => Logic.Created(obj, context);
    public ValueTask Saving(object obj, SaveContext context) => Logic.Saving(obj, context);
    public ValueTask Saved(object obj, SaveContext context) => Logic.Saved(obj, context);
    public ValueTask Deleting(object obj, DeleteContext context) => Logic.Deleting(obj, context);
    public void Validate(object obj, ValidateContext context) => Logic.Validate(obj, context);

    public override string ToString() => $"{Logic.GetType().Name} → {EntityId}";
}

/// <summary>
/// Logic for <b>every</b> entity of the application (XAF: a controller without a target type / ObjectSpace events): derive a
/// <c>sealed</c> class with a parameterless constructor in any module; the generator registers it in the module manifest (no reflection,
/// no DI scanning). It applies to every <c>[Entity]</c> of every module, unless <see cref="AppliesTo"/> narrows it.
/// <code>
/// public sealed class StampModified : GlobalLogic
/// {
///     public override bool AppliesTo(EntityDescriptor e) =&gt; e.FindMember("ModifiedAt") is { DataType: DataType.DateTime };
///     public override ValueTask OnSaving(IKeelEntityObject obj, SaveContext ctx) { obj.SetValue("ModifiedAt", ctx.Now); return default; }
/// }
/// </code>
/// <list type="bullet">
/// <item><see cref="AppliesTo"/> is evaluated <b>once per entity when the model registry is built</b> (startup) and cached; it is never
/// called per row.</item>
/// <item>Order: for each entity, global logic runs first (by <see cref="Order"/>, then the class's full name), then interface logic, then
/// the entity's own <see cref="EntityLogic{T}"/>: the most specific logic runs last and has the final word.</item>
/// <item>Trust: exactly like entity logic. Values set in OnCreated / OnSaving are trusted for member writes only; the entity-level
/// permission (Write/Create/Delete), the object scope and reference checks still apply, so global logic can never widen what the caller
/// may change.</item>
/// </list>
/// </summary>
public abstract class GlobalLogic : IBindableLogic
{
    /// <summary>Position among the global logic classes (ascending; ties by full class name).</summary>
    public virtual int Order => 0;

    /// <summary>Whether the logic runs for <paramref name="entity"/> (an <c>[Entity]</c>). Evaluated once per entity at startup.</summary>
    public virtual bool AppliesTo(EntityDescriptor entity) => true;

    /// <summary>Defaults of a new object. Synchronous: no I/O.</summary>
    public virtual void OnCreated(IKeelEntityObject obj, LogicContext context) { }
    /// <summary>Before a new or changed object is validated and written.</summary>
    public virtual ValueTask OnSaving(IKeelEntityObject obj, SaveContext context) => default;
    /// <summary>After the transaction committed; failures are logged and swallowed (see <see cref="EntityLogic{T}.OnSaved"/>).</summary>
    public virtual ValueTask OnSaved(IKeelEntityObject obj, SaveContext context) => default;
    /// <summary>Before an object is deleted; <see cref="DeleteContext.Veto"/> cancels the commit.</summary>
    public virtual ValueTask OnDeleting(IKeelEntityObject obj, DeleteContext context) => default;
    /// <summary>Custom validation rules.</summary>
    public virtual void Validate(IKeelEntityObject obj, ValidateContext context) { }

    void IBindableLogic.Created(object obj, LogicContext context) => OnCreated(Cast(obj), context);
    ValueTask IBindableLogic.Saving(object obj, SaveContext context) => OnSaving(Cast(obj), context);
    ValueTask IBindableLogic.Saved(object obj, SaveContext context) => OnSaved(Cast(obj), context);
    ValueTask IBindableLogic.Deleting(object obj, DeleteContext context) => OnDeleting(Cast(obj), context);
    void IBindableLogic.Validate(object obj, ValidateContext context) => Validate(Cast(obj), context);

    private static IKeelEntityObject Cast(object obj) =>
        obj as IKeelEntityObject ?? throw new ArgumentException("Expected a generated entity object.", nameof(obj));
}

/// <summary>
/// Logic for every entity that implements the interface (or derives from the <c>[EntityBase]</c> class) <typeparamref name="T"/> —
/// XAF's controller with an interface target type. Derive a <c>sealed</c> class with a parameterless constructor in the module that
/// declares the implementing entities: the <b>generator</b> binds it to each implementing <c>[Entity]</c> of that module at compile time
/// (no runtime type scanning; KEEL064 when none implements it, KEEL065 when <typeparamref name="T"/> is not an interface or
/// <c>[EntityBase]</c> class). Hooks, trust rules and transaction are those of <see cref="EntityLogic{T}"/>; it runs after global logic
/// and before the entity's own logic.
/// <code>
/// public interface ILockable { bool Locked { get; set; } }
/// public sealed class LockableLogic : InterfaceLogic&lt;ILockable&gt;
/// {
///     public override ValueTask OnDeleting(ILockable o, DeleteContext ctx) { if (o.Locked) ctx.Veto("Unlock it first."); return default; }
/// }
/// </code>
/// </summary>
public abstract class InterfaceLogic<T> : IBindableLogic where T : class
{
    public virtual void OnCreated(T obj, LogicContext context) { }
    public virtual ValueTask OnSaving(T obj, SaveContext context) => default;
    public virtual ValueTask OnSaved(T obj, SaveContext context) => default;
    public virtual ValueTask OnDeleting(T obj, DeleteContext context) => default;
    public virtual void Validate(T obj, ValidateContext context) { }

    void IBindableLogic.Created(object obj, LogicContext context) => OnCreated(Cast(obj), context);
    ValueTask IBindableLogic.Saving(object obj, SaveContext context) => OnSaving(Cast(obj), context);
    ValueTask IBindableLogic.Saved(object obj, SaveContext context) => OnSaved(Cast(obj), context);
    ValueTask IBindableLogic.Deleting(object obj, DeleteContext context) => OnDeleting(Cast(obj), context);
    void IBindableLogic.Validate(object obj, ValidateContext context) => Validate(Cast(obj), context);

    private static T Cast(object obj) => obj as T ?? throw new ArgumentException($"Expected {typeof(T).Name}.", nameof(obj));
}
