using System.Text;
using System.Text.Json;
using Keel.Data.Postgres.Ddl;

namespace Keel.Data.Postgres.Migrations;

/// <summary>Deterministic, handwritten JSON for <see cref="PgSnapshot"/> (indented, LF line endings, stable order).</summary>
public static class PgSnapshotJson
{
    public static string Write(PgSnapshot snapshot)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", snapshot.Version);
            Strings(w, "schemas", snapshot.Schemas);
            w.WriteStartArray("tables");
            foreach (var t in snapshot.Tables) WriteTable(w, t);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WriteTable(Utf8JsonWriter w, PgTable t)
    {
        w.WriteStartObject();
        w.WriteString("entity", t.Entity);
        w.WriteString("schema", t.Schema);
        w.WriteString("name", t.Name);
        if (t.RenamedFrom.Count > 0) Strings(w, "renamedFrom", t.RenamedFrom);
        if (t.OwnerColumn is not null) w.WriteString("ownerColumn", t.OwnerColumn);
        if (t.OwnerShared is not null) w.WriteString("ownerShared", t.OwnerShared);
        if (t.PartitionBy is not null) w.WriteString("partitionBy", t.PartitionBy);
        if (t.TreeParent is not null) w.WriteString("treeParent", t.TreeParent);
        if (t.AppPrivileges != PgTable.DefaultAppPrivileges) w.WriteString("appPrivileges", t.AppPrivileges);
        if (t.ExtraPolicies.Count > 0)
        {
            w.WriteStartArray("policies");
            foreach (var p in t.ExtraPolicies)
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteString("role", p.Role);
                w.WriteString("using", p.Using);
                if (p.Check is not null) w.WriteString("check", p.Check);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (t.ExtraGrants.Count > 0)
        {
            w.WriteStartArray("grants");
            foreach (var g in t.ExtraGrants)
            {
                w.WriteStartObject();
                w.WriteString("role", g.Role);
                w.WriteString("privileges", g.Privileges);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteStartArray("columns");
        foreach (var c in t.Columns)
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            if (c.Member is not null) w.WriteString("member", c.Member);
            w.WriteString("type", c.Type);
            if (c.Collation is not null) w.WriteString("collation", c.Collation);
            w.WriteBoolean("nullable", c.Nullable);
            if (c.Default is not null) w.WriteString("default", c.Default);
            if (c.RenamedFrom is { Count: > 0 }) Strings(w, "renamedFrom", c.RenamedFrom);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        Strings(w, "primaryKey", t.PrimaryKey);
        w.WriteStartArray("foreignKeys");
        foreach (var fk in t.ForeignKeys)
        {
            w.WriteStartObject();
            w.WriteString("name", fk.Name);
            Strings(w, "columns", fk.Columns);
            w.WriteString("refSchema", fk.RefSchema);
            w.WriteString("refTable", fk.RefTable);
            Strings(w, "refColumns", fk.RefColumns);
            if (fk.OnDelete is not null) w.WriteString("onDelete", fk.OnDelete);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("indexes");
        foreach (var i in t.Indexes)
        {
            w.WriteStartObject();
            w.WriteString("name", i.Name);
            Strings(w, "columns", i.Columns);
            if (i.Unique) w.WriteBoolean("unique", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("checks");
        foreach (var c in t.Checks)
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteString("expression", c.Expression);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
    }

    /// <summary>Parses a snapshot (JsonDocument: reflection-free). Throws <see cref="MigrationException"/> on unsupported versions.</summary>
    public static PgSnapshot Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var version = root.GetProperty("version").GetInt32();
        if (version != PgSnapshot.CurrentVersion)
            throw new MigrationException($"Unsupported snapshot version {version} (expected {PgSnapshot.CurrentVersion}).");
        var tables = root.GetProperty("tables").EnumerateArray().Select(ReadTable).ToList();
        return new PgSnapshot(version, StringList(root, "schemas"), tables);
    }

    private static PgTable ReadTable(JsonElement t) => new(
        t.GetProperty("entity").GetString()!,
        t.GetProperty("schema").GetString()!,
        t.GetProperty("name").GetString()!,
        [.. t.GetProperty("columns").EnumerateArray().Select(c => new PgColumn(
            c.GetProperty("name").GetString()!,
            c.GetProperty("type").GetString()!,
            c.GetProperty("nullable").GetBoolean(),
            OptionalString(c, "default"),
            OptionalString(c, "collation"),
            OptionalString(c, "member"),
            c.TryGetProperty("renamedFrom", out _) ? StringList(c, "renamedFrom") : null))],
        StringList(t, "primaryKey"),
        [.. t.GetProperty("foreignKeys").EnumerateArray().Select(fk => new PgForeignKey(
            fk.GetProperty("name").GetString()!, StringList(fk, "columns"),
            fk.GetProperty("refSchema").GetString()!, fk.GetProperty("refTable").GetString()!, StringList(fk, "refColumns"),
            OptionalString(fk, "onDelete")))],
        [.. t.GetProperty("indexes").EnumerateArray().Select(i => new PgIndex(i.GetProperty("name").GetString()!, StringList(i, "columns"),
            i.TryGetProperty("unique", out var u) && u.GetBoolean()))],
        [.. t.GetProperty("checks").EnumerateArray().Select(c => new PgCheck(c.GetProperty("name").GetString()!, c.GetProperty("expression").GetString()!))],
        t.TryGetProperty("renamedFrom", out _) ? StringList(t, "renamedFrom") : [],
        OptionalString(t, "ownerColumn"),
        OptionalString(t, "partitionBy"),
        OptionalString(t, "appPrivileges") ?? PgTable.DefaultAppPrivileges,
        t.TryGetProperty("policies", out var policies)
            ? [.. policies.EnumerateArray().Select(p => new PgPolicy(p.GetProperty("name").GetString()!, p.GetProperty("role").GetString()!,
                p.GetProperty("using").GetString()!, OptionalString(p, "check")))]
            : null,
        t.TryGetProperty("grants", out var grants)
            ? [.. grants.EnumerateArray().Select(g => new PgGrant(g.GetProperty("role").GetString()!, g.GetProperty("privileges").GetString()!))]
            : null,
        OptionalString(t, "treeParent"),
        OptionalString(t, "ownerShared"));

    private static string? OptionalString(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;

    private static List<string> StringList(JsonElement e, string name) =>
        [.. e.GetProperty(name).EnumerateArray().Select(v => v.GetString()!)];
}

/// <summary>A migration could not be created or applied (destructive change refused, checksum mismatch, bad snapshot, ...).</summary>
public sealed class MigrationException(string message, Exception? inner = null) : Exception(message, inner);
