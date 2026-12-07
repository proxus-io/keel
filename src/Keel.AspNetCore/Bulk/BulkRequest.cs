using System.Globalization;
using System.Text.Json;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Bulk;
using Keel.Runtime.Data;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Bulk;

/// <summary>"allOrNothing" (default): any attempted row that fails rolls the whole request back; "validOnly": failing rows are
/// reported and the others committed.</summary>
public enum BulkMode : byte { AllOrNothing, ValidOnly }

/// <summary>One selected row: its id and, when the client has it, the <c>$version</c> it saw (stale rows are reported, not written).</summary>
public readonly record struct BulkItem(Guid Id, long? Version);

/// <summary>
/// Body of <c>POST /api/data/{entityId}/bulk</c> (hand-written reader):
/// <code>{ "ids": ["…"] | "items": [{"id":"…","version":"12"}] | "all": true, "filter": {criteria},
///   "set": {"Priority": "High", "Assignee": null} | "delete": true,
///   "mode": "allOrNothing" | "validOnly", "dryRun": false, "reason": "…" }</code>
/// The selection is exactly one of <c>ids</c>, <c>items</c> or <c>all</c> (all rows matching <c>filter</c> that the caller can read).
/// <c>set</c> is read like a PATCH body (unknown / unreadable fields 400, members the caller may not write 403), then members a bulk
/// edit never sets are refused (state member 403 <c>keel.forbidden.stateMember</c>, others 400 <c>bulk.notEligible</c>).
/// </summary>
public sealed class BulkRequest
{
    public IReadOnlyList<BulkItem>? Items { get; private init; }
    public bool All { get; private init; }
    public CriteriaNode? Filter { get; private init; }
    public EntityBody? Set { get; private init; }
    public bool Delete { get; private init; }
    public BulkMode Mode { get; private init; }
    public bool DryRun { get; private init; }
    public string? Reason { get; private init; }

    /// <summary>The members set by <see cref="Set"/> (empty for a delete).</summary>
    public IReadOnlyList<MemberDescriptor> Members { get; private init; } = [];

    public static BulkRequest Parse(ReadOnlySpan<byte> utf8Json, ModelRegistry registry, EntityDescriptor entity, EntityPermissions permissions,
        int maxRows)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 64 });
        List<BulkItem>? items = null;
        bool all = false, delete = false, dryRun = false, hasDelete = false;
        CriteriaNode? filter = null;
        EntityBody? set = null;
        var mode = BulkMode.AllOrNothing;
        string? reason = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw Bad("The body must be a JSON object.");
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = Text(ref reader);
                if (!seen.Add(name)) throw Bad($"Duplicate property '{Short(name)}'.");
                if (!reader.Read()) throw Bad("Malformed JSON body.");
                switch (name)
                {
                    case "ids":
                    case "items":
                        if (items is not null) throw Bad("Send either 'ids' or 'items'.");
                        items = ReadItems(ref reader, name == "items", maxRows);
                        break;
                    case "all":
                        all = ReadBool(ref reader, name);
                        break;
                    case "filter":
                        filter = reader.TokenType == JsonTokenType.Null ? null : CriteriaJson.Read(ref reader);
                        break;
                    case "set":
                        set = EntityBodyReader.Read(ref reader, entity, permissions, BodyMode.Update);
                        break;
                    case "delete":
                        hasDelete = true;
                        delete = ReadBool(ref reader, name);
                        break;
                    case "mode":
                        mode = (reader.TokenType == JsonTokenType.String ? Text(ref reader) : null) switch
                        {
                            "allOrNothing" => BulkMode.AllOrNothing,
                            "validOnly" => BulkMode.ValidOnly,
                            _ => throw Bad("'mode' must be 'allOrNothing' or 'validOnly'."),
                        };
                        break;
                    case "dryRun":
                        dryRun = ReadBool(ref reader, name);
                        break;
                    case "reason":
                        reason = reader.TokenType == JsonTokenType.Null ? null
                            : reader.TokenType == JsonTokenType.String ? Text(ref reader) : throw Bad("'reason' must be a string.");
                        break;
                    default:
                        throw Bad($"Unknown property '{Short(name)}'.");
                }
            }
            if (reader.TokenType != JsonTokenType.EndObject || reader.Read()) throw Bad("Malformed JSON body.");
        }
        catch (JsonException ex)
        {
            throw new KeelQueryException("Malformed JSON body.", ex);
        }

        if ((items is null) == !all) throw Bad("Select rows with 'ids', 'items' or 'all': true (exactly one).");
        if (filter is not null && !all) throw Bad("'filter' needs 'all': true.");
        if (hasDelete && !delete) throw Bad("'delete' must be true when sent.");
        if (delete == (set is not null)) throw Bad("Send either 'set' (members to change) or 'delete': true.");
        var members = new List<MemberDescriptor>();
        if (set is not null)
        {
            var p = permissions;
            foreach (var m in entity.Members)
            {
                if (!set.Present[m.Index]) continue;
                if (registry.StateMachineOf(entity.Id, m.Index) is not null)
                    throw KeelForbiddenException.ForMember(MessageCodes.StateMember, m);
                if (!BulkRules.IsEligible(registry, entity, m))
                    throw new KeelQueryException($"'{m.Name}' cannot be changed in bulk.") { Code = MessageCodes.BulkNotEligible, Args = [MessageArg.Member(m)] };
                if (!BulkRules.CanEditMember(registry, p, m)) throw KeelForbiddenException.ForMember(MessageCodes.ForbiddenMember, m);
                members.Add(m);
            }
            if (members.Count == 0) throw Bad("'set' names no member to change.");
        }
        return new BulkRequest
        {
            Items = items, All = all, Filter = filter, Set = set, Delete = delete, Mode = mode, DryRun = dryRun,
            Reason = CleanReason(reason), Members = members,
        };
    }

    /// <summary>Control characters removed and trimmed; over <see cref="Http.KeelCall.MaxAuditReasonLength"/> ⇒ 400; empty ⇒ null.</summary>
    private static string? CleanReason(string? reason)
    {
        if (reason is null) return null;
        var text = new string([.. reason.Where(c => !char.IsControl(c))]).Trim();
        if (text.Length > Http.KeelCall.MaxAuditReasonLength) throw Bad($"'reason' exceeds {Http.KeelCall.MaxAuditReasonLength} characters.");
        if (!Keel.Runtime.Text.KeelText.IsStorable(text)) throw Bad("'reason' contains invalid characters.");
        return text.Length == 0 ? null : text;
    }

    private static List<BulkItem> ReadItems(ref Utf8JsonReader reader, bool objects, int maxRows)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw Bad("Expected an array of ids.");
        var list = new List<BulkItem>();
        var seen = new HashSet<Guid>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            var item = objects ? ReadItem(ref reader) : new BulkItem(ReadGuid(ref reader), null);
            if (!seen.Add(item.Id)) continue; // a duplicate id is the same row
            if (list.Count >= maxRows) throw TooMany(maxRows);
            list.Add(item);
        }
        if (list.Count == 0) throw Bad("Select at least one row.");
        return list;
    }

    private static BulkItem ReadItem(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw Bad("Expected {\"id\",\"version\"} items.");
        Guid? id = null;
        long? version = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = Text(ref reader);
            if (!reader.Read()) throw Bad("Malformed JSON body.");
            switch (name)
            {
                case "id": id = ReadGuid(ref reader); break;
                case "version":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    var text = reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var n) ? n.ToString(CultureInfo.InvariantCulture)
                        : reader.TokenType == JsonTokenType.String ? Text(ref reader) : null;
                    version = long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v
                        : throw Bad("'version' must be the row's $version.");
                    break;
                default: throw Bad($"Unknown item property '{Short(name)}'.");
            }
        }
        return new BulkItem(id ?? throw Bad("Every item needs an 'id'."), version);
    }

    private static Guid ReadGuid(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String && Guid.TryParse(Text(ref reader), out var id) ? id : throw Bad("Ids must be GUID strings.");

    /// <summary>A string token or property name; unpaired surrogates (invalid UTF-16 escapes) are a 400, never a 500.</summary>
    private static string Text(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString() ?? "";
        }
        catch (InvalidOperationException ex)
        {
            throw new KeelQueryException(Keel.Runtime.Text.KeelText.NotStorableMessage, ex);
        }
    }

    private static bool ReadBool(ref Utf8JsonReader reader, string name) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => throw Bad($"'{name}' must be a boolean."),
    };

    internal static KeelException TooMany(int max) => new Keel.Runtime.Import.KeelImportException(400, MessageCodes.BulkTooManyRows,
        [new MessageArg("max", max.ToString(CultureInfo.InvariantCulture))]);

    private static string Short(string name) => name.Length > 64 ? name[..64] : name;

    private static KeelQueryException Bad(string message) => new(message);
}
