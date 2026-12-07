using Keel.Data;
using Keel.Security;

namespace Keel.Logic;

/// <summary>
/// What every logic hook can see: the session (for related reads and writes), the caller, the session clock and the request's
/// cancellation token (<see cref="Aborted"/>).
/// </summary>
public class LogicContext(IKeelSession session, IServiceProvider? services, CancellationToken aborted = default)
{
    public IKeelSession Session { get; } = session;
    public CurrentUser User => Session.User;
    public DateTimeOffset Now => Session.Now;
    /// <summary>Application services (the request's service provider), when available.</summary>
    public IServiceProvider? Services { get; } = services;
    /// <summary>
    /// Cancelled when the request is aborted (client disconnect, server shutdown) or the caller's commit token is cancelled. Pass it
    /// to every awaited I/O call of the hook (<c>Session.GetAsync(..., cancellationToken: ctx.Aborted)</c>, HTTP clients, ...).
    /// <see cref="CancellationToken.None"/> for sessions opened without a token.
    /// </summary>
    public CancellationToken Aborted { get; } = aborted;

    /// <summary>The session is a dry run (import preview, <see cref="IKeelSession.IsDryRun"/>): nothing will be committed, so skip
    /// expensive or external work (OnSaved never runs for it).</summary>
    public bool IsDryRun => Session.IsDryRun;
}

/// <summary>Context of OnSaving / OnSaved: whether the object is new and which persistent members changed.</summary>
public sealed class SaveContext(IKeelSession session, IServiceProvider? services, bool isNew, IReadOnlyCollection<string> changed,
    CancellationToken aborted = default)
    : LogicContext(session, services, aborted)
{
    public bool IsNew { get; } = isNew;
    /// <summary>Persistent members whose value differs from the loaded (or, for new objects, the OnCreated) state.</summary>
    public IReadOnlyCollection<string> ChangedMembers { get; } = changed;
    public bool Changed(string member) => ChangedMembers.Contains(member);
}

/// <summary>Context of OnDeleting: <see cref="Veto"/> cancels the commit with a validation error.</summary>
public sealed class DeleteContext(IKeelSession session, IServiceProvider? services, CancellationToken aborted = default)
    : LogicContext(session, services, aborted)
{
    private readonly List<string> _vetoes = [];
    public IReadOnlyList<string> Vetoes => _vetoes;
    public void Veto(string message) => _vetoes.Add(message);
}

/// <summary>
/// Context of <c>EntityLogic.Validate</c>: collects validation errors of one object, per member (<see cref="Error(string, string)"/>) or
/// object-level. (Named after the hook, like <see cref="SaveContext"/> and <see cref="DeleteContext"/>; it was <c>ValidationContext</c>,
/// which clashed with <c>System.ComponentModel.DataAnnotations.ValidationContext</c> in files that use data annotations.)
/// </summary>
public sealed class ValidateContext(IKeelSession session, IServiceProvider? services, bool isNew, IReadOnlyCollection<string> changed,
    CancellationToken aborted = default)
    : LogicContext(session, services, aborted)
{
    private readonly List<(string Member, string Message)> _errors = [];
    public bool IsNew { get; } = isNew;
    public IReadOnlyCollection<string> ChangedMembers { get; } = changed;
    public bool Changed(string member) => ChangedMembers.Contains(member);
    public IReadOnlyList<(string Member, string Message)> Errors => _errors;
    /// <summary>An error of <paramref name="member"/> (shown at the field).</summary>
    public void Error(string member, string message) => _errors.Add((member, message));
    /// <summary>An object-level error.</summary>
    public void Error(string message) => _errors.Add(("", message));
}

/// <summary>Untyped view of an <see cref="EntityLogic{T}"/>, used by the runtime (no reflection: instances are created by the
/// generated module manifest).</summary>
public interface IEntityLogic
{
    string EntityId { get; }
    void Created(object obj, LogicContext context);
    ValueTask Saving(object obj, SaveContext context);
    ValueTask Saved(object obj, SaveContext context);
    ValueTask Deleting(object obj, DeleteContext context);
    void Validate(object obj, ValidateContext context);
}

/// <summary>
/// Business logic of an entity (XAF AfterConstruction / OnSaving / OnDeleting / validation). Derive a <c>sealed</c> class with a
/// parameterless constructor in the entity's module: the generator finds it and registers it in the module manifest.
/// <code>
/// public sealed class ProductLogic : EntityLogic&lt;Product&gt;
/// {
///     public override void OnCreated(Product p, LogicContext ctx) =&gt; p.OwnerId = ctx.User.UserId;
///     public override ValueTask OnSaving(Product p, SaveContext ctx) { p.UpdatedAt = ctx.Now; return default; }
///     public override void Validate(Product p, ValidateContext ctx) { if (p.Price &lt; p.Cost) ctx.Error(nameof(p.Price), "..."); }
/// }
/// </code>
/// Hooks run inside the session's transaction. Changes made in <see cref="OnCreated"/> and <see cref="OnSaving"/> are trusted
/// (they bypass member write permissions, never object permissions). <see cref="OnSaved"/> runs after the transaction committed.
/// Every context carries the request's cancellation token as <see cref="LogicContext.Aborted"/>.
/// </summary>
public abstract class EntityLogic<T> : IEntityLogic where T : class, IKeelEntity<T>
{
    public string EntityId => T.Descriptor.Id;

    /// <summary>Defaults of a new object (<c>session.Create&lt;T&gt;()</c>, <c>POST</c>, <c>GET /new</c>). Synchronous: no I/O.</summary>
    public virtual void OnCreated(T obj, LogicContext context) { }
    /// <summary>Before a new or changed object is validated and written. May change this and other objects through the session.</summary>
    public virtual ValueTask OnSaving(T obj, SaveContext context) => default;
    /// <summary>
    /// After the transaction committed (side effects such as notifications). The data is already stored, so this hook cannot fail
    /// the save: an exception is <b>logged and swallowed</b> (Error, event id 21 "Keel OnSaved logic of {EntityId} failed after the commit.", category "Keel"), counted in
    /// the <c>keel.logic.saved_failures</c> counter of the "Keel" meter and recorded as an error on the commit's activity; the
    /// response is still a success and the hooks of the remaining objects still run. There is no retry or outbox: a side effect that
    /// must not be lost needs its own durable store. <see cref="LogicContext.Aborted"/> is the request token: a client disconnect
    /// after the commit cancels it (an <see cref="OperationCanceledException"/> caused by that token propagates instead of being
    /// logged), so do not rely on it for must-run work.
    /// </summary>
    public virtual ValueTask OnSaved(T obj, SaveContext context) => default;
    /// <summary>Before an object is deleted; <see cref="DeleteContext.Veto"/> cancels the commit.</summary>
    public virtual ValueTask OnDeleting(T obj, DeleteContext context) => default;
    /// <summary>Custom validation rules (after OnSaving, together with the declarative rules).</summary>
    public virtual void Validate(T obj, ValidateContext context) { }

    void IEntityLogic.Created(object obj, LogicContext context) => OnCreated(Cast(obj), context);
    ValueTask IEntityLogic.Saving(object obj, SaveContext context) => OnSaving(Cast(obj), context);
    ValueTask IEntityLogic.Saved(object obj, SaveContext context) => OnSaved(Cast(obj), context);
    ValueTask IEntityLogic.Deleting(object obj, DeleteContext context) => OnDeleting(Cast(obj), context);
    void IEntityLogic.Validate(object obj, ValidateContext context) => Validate(Cast(obj), context);

    private static T Cast(object obj) => obj as T ?? throw new ArgumentException($"Expected {typeof(T).Name}.", nameof(obj));
}
