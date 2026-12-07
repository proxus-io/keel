using Keel.Data;
using Keel.Metadata;
using Keel.Security;

namespace Keel.Logic;

/// <summary>
/// Base class of a class declaring server actions for <typeparamref name="T"/> (XAF ViewController actions). Methods marked with
/// <see cref="ActionAttribute"/> become actions with the stable id <c>{Module}.{Entity}.{Method}</c>; the generator emits their
/// descriptors and a compile-time dispatch into the module manifest. A new instance is created per invocation.
/// </summary>
public abstract class EntityActions<T> where T : class, IKeelEntity<T>;

/// <summary>Untyped state of one action invocation (created by the runtime; wrapped by <see cref="ActionContext{T}"/>).</summary>
public sealed class ActionInvocation(ActionDescriptor action, IKeelSession session, IReadOnlyList<object> targets,
    IServiceProvider? services, CancellationToken aborted)
{
    public ActionDescriptor Action { get; } = action;
    public IKeelSession Session { get; } = session;
    /// <summary>The loaded targets, in the order of the request's ids.</summary>
    public IReadOnlyList<object> Targets { get; } = targets;
    public IServiceProvider? Services { get; } = services;
    public CancellationToken Aborted { get; } = aborted;
    /// <summary>Message shown to the user after the action ran.</summary>
    public string? Message { get; set; }
    /// <summary>Object the UI should open after the action ran.</summary>
    public (string EntityId, Guid Id)? NavigateTo { get; set; }
    /// <summary>The request's <c>reason</c> (sanitized; also recorded as the audit reason of the commit), or null.</summary>
    public string? Reason { get; set; }

    private List<string>? _vetoes;
    /// <summary>Messages of <see cref="Veto"/>: when any, the action fails with 400 and nothing is committed.</summary>
    public IReadOnlyList<string> Vetoes => _vetoes ?? [];
    /// <summary>Fails the whole action with a validation error (400) carrying <paramref name="message"/>; nothing is committed.</summary>
    public void Veto(string message) => (_vetoes ??= []).Add(message);
}

/// <summary>What an action method receives: its targets (tracked by <see cref="Session"/>), the caller and result options.
/// <typeparamref name="T"/> is the entity (<see cref="EntityActions{T}"/>) or the interface / [EntityBase] class of an
/// <see cref="InterfaceActions{T}"/>. Changes are committed after the method returns, through the full logic / validation / security pipeline.</summary>
public sealed class ActionContext<T>(ActionInvocation invocation) where T : class
{
    private T[]? _targets;

    public ActionInvocation Invocation { get; } = invocation;
    public IKeelSession Session => Invocation.Session;
    public CurrentUser User => Session.User;
    public DateTimeOffset Now => Session.Now;
    public IServiceProvider? Services => Invocation.Services;
    public CancellationToken Aborted => Invocation.Aborted;

    public IReadOnlyList<T> Targets => _targets ??= Typed(Invocation.Targets);

    /// <summary>The single target of a <see cref="Selection.Single"/> action.</summary>
    public T Target => Targets.Count == 1 ? Targets[0] : throw new InvalidOperationException($"Action '{Invocation.Action.Id}' has {Targets.Count} targets.");

    public string? Message
    {
        get => Invocation.Message;
        set => Invocation.Message = value;
    }

    public void NavigateTo(string entityId, Guid id) => Invocation.NavigateTo = (entityId, id);

    /// <summary>The request's <c>reason</c>, or null.</summary>
    public string? Reason => Invocation.Reason;

    /// <summary>Fails the whole action with 400 carrying <paramref name="message"/>; nothing is committed.</summary>
    public void Veto(string message) => Invocation.Veto(message);

    private static T[] Typed(IReadOnlyList<object> targets)
    {
        var result = new T[targets.Count];
        for (var i = 0; i < result.Length; i++)
            result[i] = targets[i] as T ?? throw new InvalidOperationException($"Target {i} is not a {typeof(T).Name}.");
        return result;
    }
}
