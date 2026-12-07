using System.Globalization;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Runtime;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// The <c>arguments</c> object of a tool call, validated at the boundary: only the tool's argument names (anything else ⇒ 400, like the
/// strict REST bodies), typed reads (string, GUID, integer, object, version) and raw copies of the values the REST handler validates itself.
/// </summary>
internal readonly struct McpArgs(JsonElement arguments)
{
    private const int MaxNameLength = 64;

    /// <summary>Rejects argument names outside <paramref name="names"/>.</summary>
    public void Allow(params string[] names)
    {
        foreach (var p in arguments.EnumerateObject())
            if (!names.Contains(p.Name, StringComparer.Ordinal))
                throw new KeelQueryException($"Unknown argument '{(p.Name.Length > MaxNameLength ? p.Name[..MaxNameLength] : p.Name)}': this tool accepts {string.Join(", ", names)}.");
    }

    private bool TryGet(string name, out JsonElement value) =>
        arguments.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;

    public string? String(string name, bool required)
    {
        if (!TryGet(name, out var value))
            return required ? throw new KeelQueryException($"'{name}' is required.") : null;
        if (value.ValueKind != JsonValueKind.String) throw new KeelQueryException($"'{name}' must be a string.");
        return value.GetString();
    }

    public Guid Guid(string name)
    {
        var text = String(name, required: true)!;
        return System.Guid.TryParse(text, out var id) ? id : throw new KeelQueryException($"'{name}' must be an object id (GUID).");
    }

    /// <summary><c>take</c>: default min(50, max); values above <paramref name="max"/> are clamped; below 1 ⇒ 400.</summary>
    public int Take(int max)
    {
        if (!TryGet("take", out var value)) return Math.Min(50, max);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var take) || take < 1)
            throw new KeelQueryException("'take' must be a positive integer.");
        return Math.Min(take, max);
    }

    /// <summary>A required JSON object argument, returned as the raw UTF-8 body.</summary>
    public byte[] Object(string name)
    {
        if (!TryGet(name, out var value)) throw new KeelQueryException($"'{name}' is required.");
        if (value.ValueKind != JsonValueKind.Object) throw new KeelQueryException($"'{name}' must be a JSON object.");
        return Body(w =>
        {
            foreach (var p in value.EnumerateObject()) p.WriteTo(w);
        });
    }

    /// <summary>The <c>version</c> argument (the object's <c>$version</c>, string or integer) as an <c>If-Match</c> value; null when absent.</summary>
    public string? IfMatch()
    {
        if (!TryGet("version", out var value)) return null;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        if (text is null || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            throw new KeelQueryException("'version' must be the object's $version.");
        return "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"";
    }

    /// <summary>An optional integer argument in <paramref name="min"/>..<paramref name="max"/>; null when absent; anything else ⇒ 400.</summary>
    public int? Integer(string name, int min, int max)
    {
        if (!TryGet(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var v) && v >= min && v <= max
            ? v : throw new KeelQueryException($"'{name}' must be an integer {min}..{max}.");
    }

    /// <summary>An optional array of 1..128-character strings (at most <paramref name="max"/>); empty when absent.</summary>
    public IReadOnlyList<string> Strings(string name, int max)
    {
        if (!TryGet(name, out var value)) return [];
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > max)
            throw new KeelQueryException($"'{name}' must be an array of at most {max} names.");
        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
            list.Add(item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 128 } s
                ? s : throw new KeelQueryException($"'{name}' must be an array of names."));
        return list;
    }

    /// <summary>Copies the present (non-null) arguments of <paramref name="names"/> as they are.</summary>
    public void Copy(Utf8JsonWriter w, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGet(name, out var value)) continue;
            w.WritePropertyName(name);
            value.WriteTo(w);
        }
    }

    /// <summary>A JSON object body written by <paramref name="writeMembers"/>.</summary>
    public static byte[] Body(Action<Utf8JsonWriter> writeMembers)
    {
        using var buffer = new PooledBufferWriter(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            writeMembers(w);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}
