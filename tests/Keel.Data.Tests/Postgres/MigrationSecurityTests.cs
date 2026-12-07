using Keel.Data.Postgres.Ddl;
using Keel.Data.Postgres.Migrations;

namespace Keel.Data.Tests.Postgres;

/// <summary>Snapshot and diff support for the audit/outbox system tables: partitioning, narrowed app privileges, extra policies/grants.</summary>
public sealed class MigrationSecurityTests
{
    private static PgSnapshot Current => PgSchemaBuilder.Build(Registry);

    private static PgSnapshot Replace(PgSnapshot s, string entity, Func<PgTable, PgTable> change) =>
        s with { Tables = [.. s.Tables.Select(t => t.Entity == entity ? change(t) : t)] };

    [Fact]
    public void SystemTables_RoundTrip_PartitionPrivilegesPoliciesAndGrants()
    {
        var json = PgSnapshotJson.Write(Current);
        var read = PgSnapshotJson.Read(json);
        var log = read.FindTable("Keel.AuditLog")!;
        Assert.Equal(("RANGE (\"at\")", "SELECT, INSERT"), (log.PartitionBy, log.AppPrivileges));
        var outbox = read.FindTable("Keel.Outbox")!;
        Assert.Equal("INSERT", outbox.AppPrivileges);
        Assert.Equal(PostgresDdl.DispatcherRole, Assert.Single(outbox.Policies!).Role);
        Assert.Equal("SELECT, UPDATE, DELETE", Assert.Single(outbox.Grants!).Privileges);
        Assert.True(MigrationDiffer.Diff(read, Current).IsEmpty);
    }

    [Fact]
    public void ChangedPrivileges_ReEmitSecurity_AndPartitionChanges_AreRefused()
    {
        var wider = Replace(Current, "Keel.AuditLog", t => t with { AppPrivileges = PgTable.DefaultAppPrivileges });
        var statements = MigrationDiffer.Diff(wider, Current).Statements;
        Assert.Contains("REVOKE ALL ON \"keel\".\"audit_log\" FROM keel_app", statements);
        Assert.Contains("GRANT SELECT, INSERT ON \"keel\".\"audit_log\" TO keel_app", statements);

        var noGrant = Replace(Current, "Keel.Outbox", t => t with { Grants = [], Policies = [] });
        var outbox = MigrationDiffer.Diff(Current, noGrant).Statements;
        Assert.Contains(outbox, s => s.StartsWith("DROP POLICY IF EXISTS \"keel_outbox_dispatch\"", StringComparison.Ordinal));
        Assert.Contains(outbox, s => s.StartsWith("REVOKE ALL ON \"keel\".\"outbox\" FROM keel_dispatcher", StringComparison.Ordinal));

        var unpartitioned = Replace(Current, "Keel.AuditLog", t => t with { PartitionBy = null });
        Assert.Throws<MigrationException>(() => MigrationDiffer.Diff(unpartitioned, Current));
    }
}
