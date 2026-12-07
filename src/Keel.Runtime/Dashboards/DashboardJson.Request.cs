using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>Who may see and edit a runtime dashboard: <c>personal</c> (owner), <c>roles</c> (<see cref="Roles"/> view), <c>tenant</c>.</summary>
public sealed record DashboardSharing(string Scope, IReadOnlyList<string> Roles, IReadOnlyList<string> EditorRoles)
{
    public static readonly DashboardSharing Personal = new("personal", [], []);

    /// <summary>The stored scope: 1 personal, 2 roles, 3 tenant.</summary>
    public short Code => Scope switch { "roles" => 2, "tenant" => 3, _ => 1 };

    public static string Name(short code) => code switch { 2 => "roles", 3 => "tenant", _ => "personal" };
}

/// <summary>A create / update / duplicate body: <c>{"doc", "sharing"?, "message"?}</c> or <c>{"title"?}</c>.</summary>
public sealed record DashboardRequest(DashboardDocument? Doc, DashboardSharing? Sharing, string? Message, string? Title);

public static partial class DashboardJson
{
    public const int MaxMessage = 500;

    /// <summary>Parses a request body (strict like the document; the document's paths start with <c>$.doc</c>).</summary>
    public static DashboardRequest ParseRequest(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > DashboardRules.MaxDocumentBytes * 2 + 8192) throw Bad($"The document exceeds {DashboardRules.MaxDocumentBytes} bytes.", "$");
        var source = new Source(utf8.ToArray());
        var r = new Utf8JsonReader(source.Bytes, ReaderOptions);
        JsonReading.Start(ref r);
        StartObject(ref r, "$");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        DashboardDocument? doc = null;
        DashboardSharing? sharing = null;
        string? message = null, title = null;
        while (NextProperty(ref r, "$", seen, out var name, out var p))
        {
            switch (name)
            {
                case "doc": doc = ReadDocument(ref r, p, source); break;
                case "sharing": sharing = ReadSharing(ref r, p); break;
                case "message":
                    message = r.TokenType == JsonTokenType.Null ? null : Str(ref r, p).Trim();
                    if (message is { Length: > MaxMessage }) throw Bad($"At most {MaxMessage} characters.", p);
                    if (message is { Length: 0 }) message = null;
                    break;
                case "title": title = Str(ref r, p).Trim(); break;
                default: throw Unknown(name, "$");
            }
        }
        JsonReading.End(ref r);
        return new DashboardRequest(doc, sharing, message, title);
    }

    private static DashboardSharing ReadSharing(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? scope = null;
        List<string>? roles = null, editors = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "scope": scope = OneOf(ref r, p, "personal", "roles", "tenant"); break;
                case "roles": roles = StrList(ref r, p, 50); break;
                case "editors":
                    StartObject(ref r, p);
                    var editorSeen = new HashSet<string>(StringComparer.Ordinal);
                    while (NextProperty(ref r, p, editorSeen, out var key, out var q))
                    {
                        if (key != "roles") throw Unknown(key, p);
                        editors = StrList(ref r, q, 50);
                    }
                    break;
                default: throw Unknown(name, path);
            }
        }
        return new DashboardSharing(scope ?? throw Bad("'scope' is required.", path), roles ?? [], editors ?? []);
    }

    /// <summary>Parses a <see cref="LocalText"/> value (a JSON string or object of language → text).</summary>
    public static LocalText ParseLocal(string json)
    {
        var r = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json), ReaderOptions);
        JsonReading.Start(ref r);
        var text = Local(ref r, "$");
        JsonReading.End(ref r);
        return text;
    }

    /// <summary>Writes <c>{"scope","roles"?,"editors"?:{"roles"}}</c>.</summary>
    public static void WriteSharing(Utf8JsonWriter w, string name, DashboardSharing sharing)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(sharing);
        w.WriteStartObject(name);
        w.WriteString("scope", sharing.Scope);
        if (sharing.Roles.Count > 0) Strings(w, "roles", sharing.Roles);
        if (sharing.EditorRoles.Count > 0)
        {
            w.WriteStartObject("editors");
            Strings(w, "roles", sharing.EditorRoles);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }
}
