using Keel.Runtime.I18n;

namespace Keel.Runtime.Import;

/// <summary>
/// A client-facing import problem (<see cref="ImportMessageCodes"/>): 400 parse / mapping errors, 409 job state, 413 size, 429 rate.
/// Arguments other than <c>entity</c> are also written as problem extension members (<c>"limit"</c>, <c>"line"</c>, <c>"max"</c>), so
/// clients can react without parsing text. <see cref="Errors"/> carries per-column mapping errors (<c>badMapping</c>).
/// </summary>
public sealed class KeelImportException : KeelException
{
    private readonly IReadOnlyDictionary<string, string[]>? _errors;

    public KeelImportException(int statusCode, string code, IReadOnlyList<MessageArg>? args = null,
        IReadOnlyDictionary<string, string[]>? errors = null)
        : base(statusCode, Format(code, args))
    {
        Code = code;
        Args = args ?? [];
        _errors = errors;
    }

    /// <summary>A 400 with literal arguments, e.g. <c>Bad(ImportMessageCodes.Malformed, ("line", "12"))</c>.</summary>
    public static KeelImportException Bad(string code, params (string Name, string Value)[] args) =>
        new(400, code, [.. args.Select(a => new MessageArg(a.Name, a.Value))]);

    /// <summary>Seconds a 429 asks the client to wait (<c>Retry-After</c>).</summary>
    public int? RetryAfterSeconds { get; init; }

    public override IReadOnlyDictionary<string, string[]>? Errors => _errors;

    public override void WriteExtensions(System.Text.Json.Utf8JsonWriter writer)
    {
        foreach (var a in Args)
            if (a.Kind == MessageArgKind.Text && a.Name is not ("value" or "entity")) writer.WriteString(a.Name, a.Value);
    }

    private static string Format(string code, IReadOnlyList<MessageArg>? args) =>
        TextSource.Format(MessageCodes.Template(code), [.. (args ?? []).Select(a => (a.Name, a.Value))]);
}
