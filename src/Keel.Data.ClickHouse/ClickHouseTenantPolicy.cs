using System.Text;
using Keel.Metadata;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

/// <summary>
/// Defense in depth for telemetry (ADR-8): the host reads ClickHouse as a dedicated, restricted user whose SELECTs pass through a
/// row policy per telemetry table, <c>tenant_id = toUUIDOrZero(getSettingOrDefault('SQL_keel_tenant_id', ''))</c>. The executor
/// sends the request tenant as the custom setting <see cref="SettingName"/> (URL argument; ClickHouse accepts custom settings with
/// the default <c>custom_settings_prefixes</c> = <c>SQL_</c>) next to the compiler's own <c>tenant_id = {p1:UUID}</c> predicate.
/// A statement without the setting sees no rows; with it, only that tenant's rows — even if a compiler bug dropped the predicate.
/// <para>Scope and limits: row policies filter reads only (INSERTs are stamped by <see cref="RowBinarySink"/> from the request
/// tenant); the setting is chosen by the host, so this guards against query-construction bugs, not against a compromised host.
/// Other users (the DDL/admin user) have no policy and keep seeing every row (<c>users_without_row_policies_can_read_rows</c>,
/// the server default).</para>
/// </summary>
public static class ClickHouseTenantPolicy
{
    /// <summary>The per-query custom setting carrying the request tenant (canonical GUID text).</summary>
    public const string SettingName = "SQL_keel_tenant_id";

    /// <summary>Name of the row policy created on every telemetry table.</summary>
    public const string PolicyName = "keel_tenant_isolation";

    /// <summary>The row filter of <see cref="PolicyName"/>.</summary>
    public const string Filter = "tenant_id = toUUIDOrZero(getSettingOrDefault('" + SettingName + "', ''))";

    /// <summary>The setting pair for <paramref name="tenantId"/> (URL argument of a query).</summary>
    public static KeyValuePair<string, string> Setting(Guid tenantId) => new(SettingName, tenantId.ToString("D"));

    /// <summary><paramref name="settings"/> plus the tenant setting.</summary>
    public static Dictionary<string, string> With(IReadOnlyDictionary<string, string> settings, Guid tenantId)
    {
        var result = new Dictionary<string, string>(settings, StringComparer.Ordinal);
        var (name, value) = Setting(tenantId);
        result[name] = value;
        return result;
    }

    /// <summary>
    /// Idempotent statements (run as an access-management user after the tables exist) that create or update the restricted
    /// <paramref name="user"/> (sha256 password), grant it SELECT and INSERT on every telemetry table and nothing else, and attach
    /// <see cref="PolicyName"/> to every telemetry table for that user.
    /// </summary>
    public static IReadOnlyList<string> Statements(ModelRegistry registry, string user, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(user);
        ArgumentException.ThrowIfNullOrEmpty(password);
        var d = ClickHouseDialect.Instance;
        var u = d.Quote(user);
        var p = Literal(password);
        var statements = new List<string>
        {
            $"CREATE USER IF NOT EXISTS {u} IDENTIFIED WITH sha256_password BY {p}",
            $"ALTER USER {u} IDENTIFIED WITH sha256_password BY {p}",
        };
        foreach (var e in registry.Entities.Where(e => e.Kind == EntityKind.Telemetry).OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var table = ClickHouseDdl.TableName(e);
            statements.Add($"GRANT SELECT, INSERT ON {table} TO {u}");
            statements.Add($"CREATE ROW POLICY OR REPLACE {d.Quote(PolicyName)} ON {table} AS PERMISSIVE FOR SELECT USING {Filter} TO {u}");
        }
        return statements;
    }

    /// <summary>A ClickHouse string literal (backslash escapes).</summary>
    public static string Literal(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var c in value)
        {
            if (c is '\\' or '\'') sb.Append('\\');
            sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }
}
