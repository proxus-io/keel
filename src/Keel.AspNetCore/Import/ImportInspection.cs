using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.AspNetCore.Meta;
using Keel.Metadata;
using Keel.Runtime.Import;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Import;

/// <summary>
/// The inspection of an uploaded file (<c>POST /data/{entityId}/import</c> 201, <c>POST /imports/{id}/inspect</c> 200): the parse
/// settings in use, the header row with up to 3 samples and a suggested member per column (<see cref="HeaderMatcher"/>), the caller's
/// importable members (translated; nothing the caller cannot write or read), the match member, the detected number / date profile and
/// the limits.
/// </summary>
internal static class ImportInspection
{
    /// <summary>Members a column may map to: eligible with create or write access, plus the key and the <c>[ImportKey]</c> when readable.</summary>
    public static List<MemberDescriptor> Candidates(EntityDescriptor entity, EntityPermissions p) =>
        [.. entity.Members.Where(m => ImportRules.Access(p, m) != ImportAccess.None || IsMatch(entity, p, m)).OrderBy(m => m.IsKey ? 0 : 1)
            .ThenBy(m => m.Order)];

    /// <summary>The key or a readable <c>[ImportKey]</c>: a column of it matches existing rows.</summary>
    public static bool IsMatch(EntityDescriptor entity, EntityPermissions p, MemberDescriptor m) =>
        (m.IsKey || ReferenceEquals(entity.ImportKey, m)) && p.CanReadMember(m.Index);

    public static void Write(Utf8JsonWriter w, KeelCall call, EntityDescriptor entity, Guid id, string fileName, ImportFileFormat format,
        LoadedSheet sheet, DateTimeOffset expiresAt)
    {
        var registry = call.Runtime.Registry;
        var p = call.Permissions.For(entity);
        var candidates = Candidates(entity, p);
        var matches = HeaderMatcher.Match(sheet.Headers, candidates, registry, call.Runtime.Catalog, call.Text,
            m => ImportRules.MatchModes(registry, call.Permissions, m));
        var limits = call.Runtime.Options.Import.Limits;
        w.WriteStartObject();
        w.WriteString("importId", id);
        w.WriteString("entity", entity.Id);
        w.WriteString("fileName", fileName);
        w.WriteString("format", ImportFormat.Name(format));
        if (sheet.Encoding is { } encoding) w.WriteString("encoding", encoding);
        if (sheet.Delimiter is { } delimiter) w.WriteString("delimiter", ImportFormat.DelimiterName(delimiter));
        if (format == ImportFileFormat.Xlsx)
        {
            w.WriteStartArray("sheets");
            foreach (var s in sheet.Sheets) w.WriteStringValue(s);
            w.WriteEndArray();
        }
        else w.WriteNull("sheets");
        w.WriteNumber("sheet", sheet.Sheet);
        w.WriteNumber("headerRow", sheet.HeaderRow);
        w.WriteNumber("rowCount", sheet.Rows.Count);
        w.WriteStartArray("columns");
        foreach (var match in matches)
        {
            w.WriteStartObject();
            w.WriteNumber("index", match.Index);
            w.WriteString("header", match.Header);
            w.WriteStartArray("samples");
            var samples = 0;
            foreach (var row in sheet.Rows)
            {
                if (samples >= 3) break;
                var text = row[match.Index].Display.Trim();
                if (text.Length == 0) continue;
                w.WriteStringValue(text.Length > 80 ? text[..80] + "…" : text);
                samples++;
            }
            w.WriteEndArray();
            if (match.Member is { } member) w.WriteString("suggested", member.Name);
            if (match.Match is { } mode) w.WriteString("suggestedMatch", ImportRules.Name(mode));
            if (match.ErrorsColumn) w.WriteBoolean("errorsColumn", true);
            if (match.Duplicate) w.WriteBoolean("duplicate", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("members");
        foreach (var m in candidates) WriteMember(w, call, entity, p, m);
        w.WriteEndArray();
        if (entity.ImportKey is { } key && p.CanReadMember(key.Index)) w.WriteString("matchMember", key.Name);
        else w.WriteNull("matchMember");
        var detected = ImportPlan.Detect(sheet, ImportLocale.Resolve(call));
        w.WriteStartObject("detected");
        w.WriteString("numberFormat", CellParser.Name(detected.Numbers));
        w.WriteString("dateFormat", CellParser.Name(detected.Dates));
        w.WriteBoolean("ambiguousNumbers", detected.AmbiguousNumbers);
        w.WriteEndObject();
        w.WriteStartObject("limits");
        w.WriteNumber("maxRows", limits.MaxRows);
        w.WriteNumber("maxColumns", limits.MaxColumns);
        w.WriteNumber("maxBytes", limits.MaxBytes);
        w.WriteNumber("maxAtomicRows", limits.MaxAtomicRows);
        w.WriteEndObject();
        w.WriteString("expiresAt", expiresAt);
        w.WriteEndObject();
    }

    private static void WriteMember(Utf8JsonWriter w, KeelCall call, EntityDescriptor entity, EntityPermissions p, MemberDescriptor m)
    {
        var access = ImportRules.Access(p, m);
        w.WriteStartObject();
        w.WriteString("name", m.Name);
        w.WriteString("caption", call.Text.Member(m));
        w.WriteString("dataType", MetaWriter.DataTypeName(m.DataType));
        w.WriteBoolean("required", m.IsRequired && !m.IsKey);
        w.WriteBoolean("create", access.HasFlag(ImportAccess.Create));
        w.WriteBoolean("write", access.HasFlag(ImportAccess.Write));
        if (IsMatch(entity, p, m)) w.WriteBoolean("match", true);
        if (m.IsKey) w.WriteBoolean("isKey", true);
        if (m.ReferenceEntityId is { } target && !m.IsKey)
        {
            w.WriteString("reference", target);
            var modes = ImportRules.MatchModes(call.Runtime.Registry, call.Permissions, m);
            w.WriteStartArray("matchModes");
            foreach (var mode in modes) w.WriteStringValue(ImportRules.Name(mode));
            w.WriteEndArray();
            // Captions of the matched target members (only modes the caller may use, so only readable members).
            w.WriteStartObject("matchCaptions");
            foreach (var mode in modes)
                if (ImportRules.MatchMember(call.Runtime.Registry.Get(target), mode) is { } matched) w.WriteString(ImportRules.Name(mode), call.Text.Member(matched));
            w.WriteEndObject();
        }
        if (m.DataType == DataType.Enum)
        {
            w.WriteStartArray("enumValues");
            foreach (var v in m.EnumValues)
            {
                w.WriteStartObject();
                w.WriteString("value", v.Name);
                w.WriteString("caption", call.Text.Enum(m.Id, v));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }
}
