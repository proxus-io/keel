using Keel.Security;

namespace Keel.Logic;

/// <summary>
/// Base class of server actions declared once for every entity that implements the interface (or derives from the <c>[EntityBase]</c>
/// class) <typeparamref name="T"/> (XAF: a ViewController with an interface target type). Methods marked with
/// <see cref="ActionAttribute"/> take <c>ActionContext&lt;T&gt;</c>. The <b>generator</b> expands each method to every implementing
/// <c>[Entity]</c> of the module at compile time, as the ordinary action <c>{Module}.{Entity}.{Method}</c> (so <c>AllowAction</c> /
/// <c>DenyAction</c>, <c>$actions</c>, meta and audit work per entity). All expansions of a method share the group id
/// <c>{Module}.*.{Method}</c>, which <c>RoleBuilder.AllowAction</c> / <c>DenyAction</c> accept to allow or deny the whole group.
/// Diagnostics: KEEL064 (no implementing entity), KEEL065 (invalid target), KEEL066 (an expanded id collides with another action).
/// </summary>
public abstract class InterfaceActions<T> where T : class;

/// <summary>
/// Base class of entity-independent actions (XAF: WindowController actions): <c>[Action]</c> methods taking
/// <see cref="AppActionContext"/> (and optionally a <c>[ParametersObject]</c>, enum or string-with-Choices parameter). Id
/// <c>{Module}.App.{Method}</c>; they have no targets and run through <c>POST /api/actions/{id}</c> with no ids. <b>Deny by default:</b>
/// only administrative roles and roles with <c>AllowAction(id)</c> may see and run them (a <c>DenyAction</c> still wins). Invalid
/// declarations are KEEL067.
/// </summary>
public abstract class AppActions;

/// <summary>What an app action method receives: the session (commit runs after the method returns, through the full logic / validation /
/// security pipeline), the caller and result options.</summary>
public sealed class AppActionContext(ActionInvocation invocation)
{
    public ActionInvocation Invocation { get; } = invocation ?? throw new ArgumentNullException(nameof(invocation));
    public IKeelSession Session => Invocation.Session;
    public CurrentUser User => Session.User;
    public DateTimeOffset Now => Session.Now;
    public IServiceProvider? Services => Invocation.Services;
    public CancellationToken Aborted => Invocation.Aborted;

    /// <summary>Message shown to the user after the action ran.</summary>
    public string? Message
    {
        get => Invocation.Message;
        set => Invocation.Message = value;
    }

    /// <summary>Object the UI should open after the action ran.</summary>
    public void NavigateTo(string entityId, Guid id) => Invocation.NavigateTo = (entityId, id);

    /// <summary>The request's <c>reason</c>, or null.</summary>
    public string? Reason => Invocation.Reason;

    /// <summary>Fails the action with 400 carrying <paramref name="message"/>; nothing is committed.</summary>
    public void Veto(string message) => Invocation.Veto(message);
}
