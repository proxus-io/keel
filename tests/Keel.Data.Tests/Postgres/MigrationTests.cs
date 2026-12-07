using Keel.Data.Postgres.Ddl;
using Keel.Data.Postgres.Migrations;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

public sealed class MigrationTests(PostgresFixture pg)
{
    private static PgSnapshot Current => PgSchemaBuilder.Build(Registry);

    private static PgSnapshot Replace(PgSnapshot s, string entity, Func<PgTable, PgTable?> change) =>
        s with { Tables = [.. s.Tables.Select(t => t.Entity == entity ? change(t) : t).OfType<PgTable>()] };

    [Fact]
    public void Snapshot_is_deterministic_and_diff_is_idempotent()
    {
        var json = PgSnapshotJson.Write(Current);
        Assert.Equal(json, PgSnapshotJson.Write(PgSchemaBuilder.Build(Registry)));
        Assert.Equal(json, PgSnapshotJson.Write(PgSnapshotJson.Read(json)));
        Assert.True(MigrationDiffer.Diff(PgSnapshotJson.Read(json), Current).IsEmpty);
        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);

        var dir = Scratch("mig-idem");
        Assert.NotNull(MigrationFiles.CreateMigration(dir, "init", Current, false, Now));
        Assert.Null(MigrationFiles.CreateMigration(dir, "again", Current, false, Now.AddMinutes(1)));
        Assert.Single(Directory.GetFiles(Path.Combine(dir, "migrations")));
    }

    [Fact]
    public async Task Additive_diff_adds_tables_columns_constraints_and_rls_and_applies()
    {
        // "Before": no Bucket table, AllTypes without the nullable 'note' and the non-nullable 'count' columns, enum check narrower.
        var before = Replace(Current, Bucket.EntityId, _ => null);
        before = Replace(before, AllTypes.EntityId, t => t with
        {
            Columns = [.. t.Columns.Where(c => c.Name is not ("note" or "count" or "bucket_id"))],
            ForeignKeys = [],
            Indexes = [],
            Checks = [.. t.Checks.Select(c => c.Name == "ck_all_types_shade" ? c with { Expression = "\"shade\" IN (1, 2)" } : c)],
        });
        var plan = MigrationDiffer.Diff(before, Current);
        Assert.Empty(plan.Destructive);
        var sql = plan.ToSql();
        Assert.Contains("CREATE TABLE IF NOT EXISTS \"probe\".\"bucket\"", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE \"probe\".\"all_types\" ADD COLUMN \"note\" text COLLATE \"C\";", sql, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN \"count\" integer NOT NULL DEFAULT 0;", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER COLUMN \"count\" DROP DEFAULT;", sql, StringComparison.Ordinal);
        Assert.Contains("ADD CONSTRAINT \"fk_all_types_bucket_id\" FOREIGN KEY (\"tenant_id\", \"bucket_id\")", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE POLICY keel_tenant_isolation ON \"probe\".\"bucket\"", sql, StringComparison.Ordinal);
        Assert.Contains("ADD CONSTRAINT \"ck_all_types_shade\" CHECK (\"shade\" IN (1, 2, 7))", sql, StringComparison.Ordinal);
        Assert.Single(plan.Statements, x => x.EndsWith("ENABLE ROW LEVEL SECURITY", StringComparison.Ordinal)); // only the new table

        // Apply "before" then the additive migration to a real database (rows present while adding NOT NULL columns).
        var database = await pg.CreateDatabaseAsync("additive");
        var dir = Scratch("mig-add");
        MigrationFiles.CreateMigration(dir, "before", before, false, Now);
        await ApplyAsync(dir, database);
        await pg.AdminQueryAsync("""
            INSERT INTO probe.all_types (tenant_id, name, big, amount, ratio, flag, token, at, utc, day, shade, data)
            VALUES (gen_random_uuid(), 'x', 0, 0, 0, false, gen_random_uuid(), now(), now(), CURRENT_DATE, 1, '{}') RETURNING 1
            """, database);
        Assert.NotNull(MigrationFiles.CreateMigration(dir, "additive", Current, false, Now.AddMinutes(1)));
        Assert.Single(await ApplyAsync(dir, database));
        var columns = await pg.AdminQueryAsync(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'probe' AND table_name = 'all_types' AND column_name IN ('note','count','bucket_id') ORDER BY 1",
            database);
        Assert.Equal(["bucket_id", "count", "note"], columns);
        Assert.Empty(await ApplyAsync(dir, database)); // nothing pending
    }

    [Fact]
    public async Task Renamed_members_and_entities_emit_renames_instead_of_drops()
    {
        var before = Replace(Current, AllTypes.EntityId, t => t with
        {
            Columns = [.. t.Columns.Select(c => c.Name == "code" ? c with { Name = "legacy_code", Member = "LegacyCode", RenamedFrom = null } : c)],
            ForeignKeys = [.. t.ForeignKeys.Select(fk => fk with { RefTable = "pail" })],
        });
        before = Replace(before, Bucket.EntityId, t => t with { Entity = "Probe.Pail", Name = "pail" });
        var current = Replace(Current, Bucket.EntityId, t => t with { RenamedFrom = ["Pail"] });

        var plan = MigrationDiffer.Diff(before, current);
        Assert.Empty(plan.Destructive);
        Assert.Contains("ALTER TABLE \"probe\".\"all_types\" RENAME COLUMN \"legacy_code\" TO \"code\"", plan.Statements);
        Assert.Contains("ALTER TABLE \"probe\".\"pail\" RENAME TO \"bucket\"", plan.Statements);

        var database = await pg.CreateDatabaseAsync("rename");
        var dir = Scratch("mig-rename");
        MigrationFiles.CreateMigration(dir, "before", before, false, Now);
        MigrationFiles.CreateMigration(dir, "rename", current, false, Now.AddMinutes(1));
        Assert.Equal(2, (await ApplyAsync(dir, database)).Count);
        Assert.Equal(["bucket"], await pg.AdminQueryAsync("SELECT table_name FROM information_schema.tables WHERE table_schema = 'probe' AND table_name IN ('bucket','pail')", database));
        Assert.Equal(["code"], await pg.AdminQueryAsync("SELECT column_name FROM information_schema.columns WHERE table_schema = 'probe' AND table_name = 'all_types' AND column_name IN ('code','legacy_code')", database));
    }

    [Fact]
    public void Destructive_changes_are_refused_unless_allowed_and_then_commented_out()
    {
        var before = Replace(Current, AllTypes.EntityId, t => t with { Columns = [.. t.Columns, new PgColumn("obsolete", "text", true, Member: "Obsolete")] });
        before = Replace(before, Bucket.EntityId, t => t with
        {
            Columns = [.. t.Columns.Select(c => c.Name == "name" ? c with { Type = "text", Nullable = true } : c)],
        });
        before = before with { Tables = [.. before.Tables, new PgTable("Probe.Gone", "probe", "gone", [new PgColumn("tenant_id", "uuid", false)], ["tenant_id"], [], [], [], [])] };

        var dir = Scratch("mig-destructive");
        File.WriteAllText(Path.Combine(dir, MigrationFiles.SnapshotFile), PgSnapshotJson.Write(before));
        var ex = Assert.Throws<MigrationException>(() => MigrationFiles.CreateMigration(dir, "cleanup", Current, false, Now));
        Assert.Contains("ALTER TABLE \"probe\".\"all_types\" DROP COLUMN \"obsolete\"", ex.Message, StringComparison.Ordinal);
        Assert.Contains("DROP TABLE \"probe\".\"gone\"", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ALTER COLUMN \"name\" SET NOT NULL", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ALTER COLUMN \"name\" TYPE varchar(50) COLLATE \"C\" USING \"name\"::varchar(50)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("--allow-destructive", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(dir, "migrations")));

        var path = MigrationFiles.CreateMigration(dir, "cleanup", Current, true, Now)!;
        var sql = File.ReadAllText(path);
        Assert.Contains("-- ALTER TABLE \"probe\".\"all_types\" DROP COLUMN \"obsolete\";", sql, StringComparison.Ordinal);
        Assert.Contains("-- DROP TABLE \"probe\".\"gone\";", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDROP", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Checksum_mismatch_of_an_applied_migration_aborts()
    {
        var database = await pg.CreateDatabaseAsync("checksum");
        var dir = Scratch("mig-checksum");
        var path = MigrationFiles.CreateMigration(dir, "init", Current, false, Now)!;
        Assert.Single(await ApplyAsync(dir, database));
        await File.AppendAllTextAsync(path, "\n-- edited after apply\n");
        var ex = await Assert.ThrowsAsync<MigrationException>(() => ApplyAsync(dir, database));
        Assert.Contains("Checksum mismatch", ex.Message, StringComparison.Ordinal);
        Assert.Equal(["1"], await pg.AdminQueryAsync("SELECT count(*) FROM keel_meta.keel_migrations", database));
    }

    [Fact]
    public async Task Migrate_pending_reports_pending_files_and_a_database_ahead_with_exit_codes()
    {
        var database = await pg.CreateDatabaseAsync("pending");
        var dir = Scratch("mig-pending");
        MigrationFiles.CreateMigration(dir, "init", Current, false, Now);
        var settings = new Keel.Tooling.KeelSettings(new Dictionary<string, string?>
        {
            [Keel.Tooling.KeelSettings.Keys.DatabaseDirectory] = dir,
            [Keel.Tooling.KeelSettings.Keys.OwnerConnectionString] = pg.OwnerConnectionString(database),
        });
        Task<int> Pending(TextWriter output) => Keel.Tooling.KeelCommands.RunAsync(["keel", "migrate", "pending"], Registry, settings, output);
        var output = new StringWriter();
        Assert.Equal(3, await Pending(output)); // no history table yet: every file is pending
        Assert.Contains("pending: ", output.ToString(), StringComparison.Ordinal);
        await ApplyAsync(dir, database);
        Assert.Equal(0, await Pending(TextWriter.Null));
        // An id this build does not know (a newer release applied it): the database is ahead.
        await pg.AdminQueryAsync("INSERT INTO keel_meta.keel_migrations (id, checksum) VALUES ('29990101000000_newer', 'x') RETURNING 1", database);
        output = new StringWriter();
        Assert.Equal(4, await Pending(output));
        Assert.Contains("database is ahead): 29990101000000_newer", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(await ApplyAsync(dir, database)); // apply ignores it (a rolled-back release re-runs its migration Job safely)
    }

    [Theory]
    [InlineData("varchar(10)", "varchar(20)", true)]
    [InlineData("varchar(20)", "varchar(10)", false)]
    [InlineData("varchar(20)", "text", true)]
    [InlineData("text", "varchar(20)", false)]
    [InlineData("integer", "bigint", true)]
    [InlineData("bigint", "integer", false)]
    [InlineData("numeric(18,4)", "numeric(20,4)", true)]
    [InlineData("numeric(18,4)", "numeric(18,6)", false)]
    [InlineData("numeric(18,4)", "numeric(20,6)", true)]
    [InlineData("uuid", "text", false)]
    public void Widening_type_changes_are_additive(string from, string to, bool widening) =>
        Assert.Equal(widening, MigrationDiffer.IsWidening(from, to));

    [Fact]
    public void Unique_keys_become_tenant_scoped_unique_indexes_and_round_trip()
    {
        var product = Current.FindTable(Sample.Inventory.Product.EntityId)!;
        var index = Assert.Single(product.Indexes, i => i.Unique);
        Assert.Equal(("uq_product_sku", "tenant_id,sku"), (index.Name, string.Join(",", index.Columns)));
        var json = PgSnapshotJson.Write(Current);
        Assert.Contains("\"unique\": true", json, StringComparison.Ordinal);
        Assert.True(PgSnapshotJson.Read(json).FindTable(Sample.Inventory.Product.EntityId)!.Indexes.Single(i => i.Name == index.Name).Unique);

        // Adding [Unique] creates the index; turning a plain index into a unique one recreates it.
        var without = Replace(Current, Sample.Inventory.Product.EntityId, t => t with { Indexes = [.. t.Indexes.Where(i => !i.Unique)] });
        var plan = MigrationDiffer.Diff(without, Current);
        Assert.Equal(["CREATE UNIQUE INDEX IF NOT EXISTS \"uq_product_sku\" ON \"inventory\".\"product\" (\"tenant_id\", \"sku\")"],
            plan.Statements.Where(s => s.Contains("uq_product_sku", StringComparison.Ordinal)));
        var plain = Replace(Current, Sample.Inventory.Product.EntityId, t => t with
        {
            Indexes = [.. t.Indexes.Select(i => i.Unique ? i with { Unique = false } : i)],
        });
        var recreate = MigrationDiffer.Diff(plain, Current).Statements.Where(s => s.Contains("uq_product_sku", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, recreate.Count);
        Assert.StartsWith("DROP INDEX", recreate[0], StringComparison.Ordinal);
        Assert.Contains(MigrationDiffer.Diff(Current, without).Statements, s => s.StartsWith("DROP INDEX", StringComparison.Ordinal));
    }

    [Fact]
    public void Long_constraint_names_are_truncated_deterministically()
    {
        var name = PgNames.Of("fk", new string('t', 40), new string('c', 40));
        Assert.Equal(63, name.Length);
        Assert.Equal(name, PgNames.Of("fk", new string('t', 40), new string('c', 40)));
        Assert.NotEqual(name, PgNames.Of("fk", new string('t', 40), new string('c', 39) + "d"));
    }

    [Fact]
    public async Task Adding_a_hierarchy_backfills_materialized_paths_of_existing_rows()
    {
        var l = Location.Descriptor;
        var before = Replace(Current, l.Id, t => t with
        {
            Columns = [.. t.Columns.Where(c => c.Name != HierarchyDescriptor.PathColumn)],
            Indexes = [.. t.Indexes.Where(i => !i.Columns.Contains(HierarchyDescriptor.PathColumn))],
            TreeParent = null,
        });
        var plan = MigrationDiffer.Diff(before, Current);
        Assert.Empty(plan.Destructive);
        Assert.Contains("WITH RECURSIVE tree", plan.ToSql(), StringComparison.Ordinal);

        var database = await pg.CreateDatabaseAsync("treebackfill");
        var dir = Scratch("mig-tree");
        MigrationFiles.CreateMigration(dir, "before", before, false, Now);
        await ApplyAsync(dir, database);
        var table = $"\"{l.Schema}\".\"{l.Table}\"";
        await pg.AdminQueryAsync($"""
            INSERT INTO {table} (tenant_id, id, name, kind, parent_id) VALUES
              ('00000000-0000-0000-0000-0000000000aa', '00000000-0000-0000-0000-000000000001', 'root', 0, NULL),
              ('00000000-0000-0000-0000-0000000000aa', '00000000-0000-0000-0000-000000000002', 'child', 1, '00000000-0000-0000-0000-000000000001'),
              ('00000000-0000-0000-0000-0000000000aa', '00000000-0000-0000-0000-000000000003', 'leaf', 2, '00000000-0000-0000-0000-000000000002')
            RETURNING 1
            """, database);
        Assert.NotNull(MigrationFiles.CreateMigration(dir, "tree", Current, false, Now.AddMinutes(1)));
        Assert.Single(await ApplyAsync(dir, database));
        var paths = await pg.AdminQueryAsync($"SELECT tree_path FROM {table} ORDER BY id", database);
        const string a = "00000000000000000000000000000001", b = "00000000000000000000000000000002", c = "00000000000000000000000000000003";
        Assert.Equal([$"/{a}/", $"/{a}/{b}/", $"/{a}/{b}/{c}/"], paths);
        var force = await pg.AdminQueryAsync($"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = '{table}'::regclass", database);
        Assert.Equal(["true"], force);
    }

    private async Task<IReadOnlyList<string>> ApplyAsync(string dir, string database)
    {
        await using var owner = new NpgsqlSlimDataSourceBuilder(pg.OwnerConnectionString(database)).Build();
        return await new MigrationRunner(owner).ApplyAsync(dir);
    }
}
