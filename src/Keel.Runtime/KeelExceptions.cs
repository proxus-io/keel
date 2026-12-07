namespace Keel.Runtime;

/// <summary>
/// Base of all client-facing Keel errors. <see cref="StatusCode"/> is the HTTP status the host maps it to
/// (ProblemDetails). Messages are safe to return to the caller: they never reveal data the caller cannot read.
/// </summary>
public abstract class KeelException(int statusCode, string message, Exception? inner = null) : Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;

    /// <summary>
    /// Machine-readable reason (<see cref="I18n.MessageCodes"/>), written as the problem's <c>"code"</c>; the host translates the detail
    /// with <c>msg:{code}</c> and <see cref="Args"/> in the caller's locale (else <see cref="Exception.Message"/>, English, is kept).
    /// </summary>
    public virtual string? Code { get; init; }

    /// <summary>Arguments of the translated message (captions are resolved in the caller's locale).</summary>
    public IReadOnlyList<MessageArg> Args { get; init; } = [];

    /// <summary>Validation errors by member name ("" = object-level), written as the problem's <c>errors</c> extension; null = none.</summary>
    public virtual IReadOnlyDictionary<string, string[]>? Errors => null;

    /// <summary>Extra problem-details members (e.g. <c>invalidIds</c>) beyond <c>errors</c>.</summary>
    public virtual void WriteExtensions(System.Text.Json.Utf8JsonWriter writer) { }
}

/// <summary>Kind of a <see cref="MessageArg"/>: literal text or a model id whose caption is resolved per locale.</summary>
public enum MessageArgKind : byte { Text, Entity, Member, Action }

/// <summary>A named message argument: <c>{entity}</c> = <see cref="Entity"/>(id) etc.</summary>
public readonly record struct MessageArg(string Name, string Value, MessageArgKind Kind = MessageArgKind.Text)
{
    public static MessageArg Entity(Keel.Metadata.EntityDescriptor e) => new("entity", e.Id, MessageArgKind.Entity);
    public static MessageArg Member(Keel.Metadata.MemberDescriptor m) => new("member", m.Id, MessageArgKind.Member);
    public static MessageArg Action(Keel.Metadata.ActionDescriptor a) => new("action", a.Id, MessageArgKind.Action);
}

/// <summary>400: malformed or invalid query/criteria/body. Unknown and unreadable fields share one message.</summary>
public class KeelQueryException(string message, Exception? inner = null) : KeelException(400, message, inner)
{
    /// <summary>The member a value error belongs to (body validation); reported as <c>errors: { Field: [message] }</c>.</summary>
    public string? Field { get; init; }

    public override IReadOnlyDictionary<string, string[]>? Errors =>
        Field is null ? null : new Dictionary<string, string[]>(StringComparer.Ordinal) { [Field] = [Message] };

    /// <summary>The single message used for both unknown and unreadable fields (no existence oracle).</summary>
    public static KeelQueryException Inaccessible(string field) => new($"Unknown or inaccessible field '{field}'.");

    /// <summary>The single message for a reference to a missing object, an object the caller cannot read, and a delete of a
    /// still-referenced object (no existence oracle through foreign keys).</summary>
    public const string MissingReferenceMessage = "A referenced object does not exist or is still referenced.";

    public static KeelQueryException MissingReference() => new(MissingReferenceMessage) { Code = I18n.MessageCodes.MissingReference };
}

/// <summary>400: the criteria or query JSON violates the wire format or a size limit. <see cref="Path"/> is a JSONPath-like location.</summary>
public sealed class CriteriaFormatException(string message, string path, Exception? inner = null)
    : KeelQueryException($"{message} (at {path})", inner)
{
    public string Path { get; } = path;
}

/// <summary>403: the caller may not perform the operation (type level) or may not write a member.</summary>
public sealed class KeelForbiddenException(string message) : KeelException(403, message)
{
    /// <summary>403 for a type-level operation on <paramref name="entity"/> (<c>keel.forbidden.create|write|delete|read|export|history</c>).</summary>
    public static KeelForbiddenException For(string code, Keel.Metadata.EntityDescriptor entity) =>
        new(TextOf(code, entity.Caption)) { Code = code, Args = [MessageArg.Entity(entity)] };

    /// <summary>403 for a member the caller may not write (<c>keel.forbidden.member</c> / <c>keel.forbidden.readOnly</c>).</summary>
    public static KeelForbiddenException ForMember(string code, Keel.Metadata.MemberDescriptor member) =>
        new(I18n.TextSource.Format(I18n.MessageCodes.Template(code), [("member", member.Name)])) { Code = code, Args = [new("member", member.Id, MessageArgKind.Member)] };

    private static string TextOf(string code, string caption) => I18n.TextSource.Format(I18n.MessageCodes.Template(code), [("entity", caption)]);
}

/// <summary>404: the object does not exist or is not readable by the caller (indistinguishable on purpose).</summary>
public sealed class KeelNotFoundException(string message = "Not found.") : KeelException(404, message)
{
    public override string? Code { get; init; } = message == "Not found." ? I18n.MessageCodes.NotFound : null;
}

/// <summary>
/// 400 validation problem: one or more rules failed (annotations, [Unique], [RuleCriteria], EntityLogic.Validate, OnDeleting vetoes).
/// <see cref="Errors"/> maps member names to messages; <c>""</c> holds object-level messages. Messages never contain values of other
/// objects or tenants.
/// </summary>
public sealed class KeelValidationException : KeelQueryException
{
    private readonly Dictionary<string, string[]> _errors;

    public KeelValidationException(IReadOnlyDictionary<string, string[]> errors, IReadOnlyDictionary<string, string[]>? codes = null,
        string? summary = null)
        : base(summary is not null && errors.Sum(e => e.Value.Length) != 1 ? summary : Summary(errors))
    {
        _errors = new Dictionary<string, string[]>(errors, StringComparer.Ordinal);
        ErrorCodes = codes;
    }

    /// <summary>The summary of several errors is translatable; a single error's message already is the (localized) error itself.</summary>
    public override string? Code
    {
        get => _errors.Sum(e => e.Value.Length) == 1 ? null : I18n.MessageCodes.ValidationFailed;
        init { }
    }

    /// <summary>Message codes per member, parallel to <see cref="Errors"/> (problem <c>"errorCodes"</c>); null when not known.</summary>
    public IReadOnlyDictionary<string, string[]>? ErrorCodes { get; }

    public KeelValidationException(string member, string message)
        : this(new Dictionary<string, string[]>(StringComparer.Ordinal) { [member] = [message] }) { }

    public override IReadOnlyDictionary<string, string[]> Errors => _errors;

    private static string Summary(IReadOnlyDictionary<string, string[]> errors)
    {
        var all = errors.SelectMany(e => e.Value).ToList();
        return all.Count == 1 ? all[0] : "One or more validation errors occurred.";
    }
}

/// <summary>400: some targets of an action do not satisfy its TargetCriteria (<c>invalidIds</c> lists them).</summary>
public sealed class KeelActionTargetException(IReadOnlyList<Guid> invalidIds)
    : KeelQueryException(invalidIds.Count == 1
        ? "The action cannot be run on the selected object."
        : $"The action cannot be run on {invalidIds.Count} of the selected objects.")
{
    public IReadOnlyList<Guid> InvalidIds { get; } = invalidIds;

    public override void WriteExtensions(System.Text.Json.Utf8JsonWriter writer)
    {
        writer.WriteStartArray("invalidIds");
        foreach (var id in InvalidIds) writer.WriteStringValue(id);
        writer.WriteEndArray();
    }
}

/// <summary>
/// 503: the database cancelled a statement that ran longer than the configured statement timeout
/// (<c>Keel:Database:StatementTimeout</c>, PostgreSQL <c>statement_timeout</c>) or the client-side command timeout expired. The
/// message names no SQL, values or tables; the problem carries <c>"code": "timeout"</c>.
/// </summary>
public sealed class KeelTimeoutException(Exception? inner = null) : KeelException(503, DefaultMessage, inner)
{
    public const string DefaultMessage = "The request took too long and was cancelled. Narrow the filter or try again later.";

    public override string? Code { get; init; } = I18n.MessageCodes.Timeout;
}

/// <summary>
/// 409 optimistic-concurrency conflict: the object changed (or was deleted) since the caller read the version it sent
/// (<c>If-Match</c>, <c>$version</c>). The problem carries <c>"code": "concurrency"</c> so clients can offer a reload.
/// </summary>
public sealed class KeelConcurrencyException() : KeelException(409, DefaultMessage)
{
    public const string DefaultMessage = "This record was changed by another user. Reload it and apply your changes again.";

    public override string? Code { get; init; } = I18n.MessageCodes.Concurrency;
}

/// <summary>400 <c>export.tooManyRows</c>: the export matches more rows than <c>Keel:Export:MaxRows</c>.</summary>
public sealed class KeelExportLimitException(int maxRows)
    : KeelQueryException($"The export is limited to {maxRows} rows; narrow the filter.")
{
    public int MaxRows { get; } = maxRows;

    public override string? Code { get; init; } = I18n.MessageCodes.ExportTooManyRows;

    public override void WriteExtensions(System.Text.Json.Utf8JsonWriter writer) => writer.WriteNumber("maxRows", MaxRows);
}
