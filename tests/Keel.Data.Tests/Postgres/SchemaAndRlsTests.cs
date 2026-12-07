using Keel.Data.Postgres;
using Keel.Data.Postgres.Ddl;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

public sealed class SchemaAndRlsTests(PostgresFixture pg)
{
    [Fact]
    public async Task Ddl_applies_cleanly_with_rls_forced_and_owner_role()
    {
        var tables = await pg.AdminQueryAsync("""
            SELECT n.nspname || '.' || c.relname || ':' || c.relrowsecurity || ':' || c.relforcerowsecurity || ':' || pg_get_userbyid(c.relowner)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition AND n.nspname IN ('inventory', 'telemetry', 'probe', 'keel') ORDER BY 1
            """);
        // Entity tables plus the hidden many-to-many link tables (tenant-scoped with the same forced RLS).
        var entities = Registry.Entities.Where(e => e.Kind == EntityKind.Entity).ToList();
        var expected = entities.Select(e => $"{e.Schema}.{e.Table}")
            .Concat(entities.SelectMany(e => e.Collections).Where(c => c.Link is not null).Select(c => $"{c.Link!.Schema}.{c.Link.Table}"))
            .Concat(PgSystemTables.All.Select(t => $"{t.Schema}.{t.Name}"))
            .Select(t => $"{t}:true:true:{PostgresDdl.OwnerRole}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, tables);

        var policies = await pg.AdminQueryAsync("SELECT count(*) FROM pg_policies WHERE policyname = 'keel_tenant_isolation'");
        Assert.Equal(expected.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), policies[0]);

        // Partitions of keel.audit_log carry no policies of their own: the app role has no privilege on them, only on the parent.
        var partitionGrants = await pg.AdminQueryAsync(
            "SELECT has_table_privilege('keel_app', 'keel.audit_log_default', 'SELECT') || ':' || has_table_privilege('keel_app', 'keel.audit_log_default', 'INSERT')");
        Assert.Equal("false:false", partitionGrants.Single());

        var owner = await pg.AdminQueryAsync("SELECT tablename || ':' || permissive FROM pg_policies WHERE policyname = 'keel_owner' ORDER BY tablename");
        Assert.Equal(["alarm_seen:RESTRICTIVE", "dashboard:RESTRICTIVE", "dashboard_version:RESTRICTIVE", "notification:RESTRICTIVE", "object_set:RESTRICTIVE", "schedule:RESTRICTIVE", "user_device:RESTRICTIVE", "user_settings:RESTRICTIVE", "view_variant:RESTRICTIVE"], owner);

        var app = await pg.AdminQueryAsync("SELECT rolsuper || ':' || rolbypassrls || ':' || rolcanlogin FROM pg_roles WHERE rolname = 'keel_app'");
        Assert.Equal("false:false:true", app.Single());

        var defaults = await pg.AdminQueryAsync("""
            SELECT column_name || '=' || column_default FROM information_schema.columns
            WHERE table_schema = 'inventory' AND table_name = 'product' AND column_default IS NOT NULL ORDER BY 1
            """);
        Assert.Equal(["id=uuidv7()", "updated_at=now()"], defaults);

        var collation = await pg.AdminQueryAsync(
            "SELECT collation_name FROM information_schema.columns WHERE table_schema = 'inventory' AND table_name = 'product' AND column_name = 'name'");
        Assert.Equal("C", collation.Single());
    }

    [Fact]
    public async Task Rls_isolates_tenants_and_hides_everything_without_a_tenant()
    {
        var a = NewContext();
        var b = NewContext();
        await InsertCategoryAsync(a, "A-1");
        await InsertCategoryAsync(a, "A-2");
        await InsertCategoryAsync(b, "B-1");

        // No tenant predicate in the SQL: RLS alone must restrict the rows.
        Assert.Equal(["A-1", "A-2"], await NamesAsync(a));
        Assert.Equal(["B-1"], await NamesAsync(b));
        Assert.Empty(await NamesAsync(null));

        // The owner role is subject to RLS too (FORCE).
        await using var owner = new NpgsqlConnection(pg.OwnerConnectionString());
        await owner.OpenAsync();
        await using (var command = new NpgsqlCommand("SELECT count(*) FROM inventory.category", owner))
            Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task ViewVariants_are_visible_to_their_owner_only_even_without_a_where_clause()
    {
        var alice = NewContext();
        var bob = new CriteriaContext(Guid.CreateVersion7(), alice.TenantId, alice.Now);
        foreach (var (who, name) in new[] { (alice, "A"), (bob, "B") })
        {
            await using var connection = await pg.App.OpenConnectionAsync();
            await using var batch = new NpgsqlBatch(connection);
            batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(who));
            var insert = new NpgsqlBatchCommand(
                "INSERT INTO keel.view_variant (tenant_id, owner_id, view_id, name, state) VALUES ($1, $2, 'V', $3, '{}'::jsonb)");
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = who.TenantId });
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = who.UserId });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = name });
            batch.BatchCommands.Add(insert);
            await batch.ExecuteNonQueryAsync();
        }
        Assert.Equal(["A"], await VariantNamesAsync(alice));
        Assert.Equal(["B"], await VariantNamesAsync(bob));
        Assert.Empty(await VariantNamesAsync(NewContext())); // another tenant

        // Writing a row owned by someone else is rejected by the RESTRICTIVE owner policy.
        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = await pg.App.OpenConnectionAsync();
            await using var batch = new NpgsqlBatch(connection);
            batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(alice));
            var insert = new NpgsqlBatchCommand(
                "INSERT INTO keel.view_variant (tenant_id, owner_id, view_id, name, state) VALUES ($1, $2, 'V', 'X', '{}'::jsonb)");
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = alice.TenantId });
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = bob.UserId });
            batch.BatchCommands.Add(insert);
            await batch.ExecuteNonQueryAsync();
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    private async Task<List<string>> VariantNamesAsync(CriteriaContext context)
    {
        await using var connection = await pg.App.OpenConnectionAsync();
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(context));
        batch.BatchCommands.Add(new NpgsqlBatchCommand("SELECT name FROM keel.view_variant ORDER BY name"));
        await using var reader = await batch.ExecuteReaderAsync();
        await reader.NextResultAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    [Fact]
    public async Task Rls_rejects_writes_into_another_tenant()
    {
        var a = NewContext();
        var b = NewContext();
        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = await pg.App.OpenConnectionAsync();
            await using var batch = new NpgsqlBatch(connection);
            batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(a));
            var insert = new NpgsqlBatchCommand("INSERT INTO inventory.category (tenant_id, name) VALUES ($1, 'x')");
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = b.TenantId });
            batch.BatchCommands.Add(insert);
            await batch.ExecuteNonQueryAsync();
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        // keel_app cannot disable RLS or touch DDL.
        var ddl = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = await pg.App.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("ALTER TABLE inventory.category DISABLE ROW LEVEL SECURITY", connection);
            await command.ExecuteNonQueryAsync();
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ddl.SqlState);
    }

    [Fact]
    public async Task Tenant_setting_is_transaction_local_on_pooled_connections()
    {
        var a = NewContext();
        await InsertCategoryAsync(a, "pooled");
        Assert.Equal(["pooled"], await NamesAsync(a));
        // Same pool, next use without set_config: nothing leaks from the previous transaction.
        for (var i = 0; i < 5; i++) Assert.Empty(await NamesAsync(null));
    }

    private async Task InsertCategoryAsync(CriteriaContext context, string name)
    {
        await using var connection = await pg.App.OpenConnectionAsync();
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(context));
        var insert = new NpgsqlBatchCommand("INSERT INTO inventory.category (tenant_id, name) VALUES ($1, $2)");
        insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = context.TenantId });
        insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = name });
        batch.BatchCommands.Add(insert);
        await batch.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Display_member_gets_a_lookup_index_that_serves_the_lookup_order()
    {
        var table = PgSchemaBuilder.Build(Registry).FindTable(Product.EntityId)!;
        var index = Assert.Single(table.Indexes, i => i.Name.StartsWith("ixd_", StringComparison.Ordinal));
        Assert.Equal("ixd_product_name", index.Name);
        Assert.Equal(["tenant_id", "name", "id"], index.Columns);
        Assert.Contains("CREATE INDEX IF NOT EXISTS \"ixd_product_name\" ON \"inventory\".\"product\" (\"tenant_id\", \"name\", \"id\")",
            PostgresDdl.Generate(Registry), StringComparison.Ordinal);
        // StockMovement's display member is a DateTime: the lookup order is still (display, key).
        Assert.Equal(["tenant_id", "moved_at", "id"], PgSchemaBuilder.DisplayIndex(StockMovement.Descriptor)!.Columns);

        // The compiled lookup (ORDER BY display, key LIMIT n) is read in index order: no Sort node even with sorting penalized.
        var spec = Pg.BuildLookup(Product.Descriptor, null, 20, Admin(Product.Descriptor), NewContext());
        await using var connection = new NpgsqlConnection(pg.ConnectionString("postgres", "postgres"));
        await connection.OpenAsync();
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(new NpgsqlBatchCommand("SELECT set_config('enable_sort', 'off', false), set_config('enable_seqscan', 'off', false)"));
        var explain = PgValues.Command(spec);
        explain.CommandText = "EXPLAIN (COSTS OFF) " + spec.Sql;
        batch.BatchCommands.Add(explain);
        await using var reader = await batch.ExecuteReaderAsync();
        await reader.NextResultAsync();
        var plan = new List<string>();
        while (await reader.ReadAsync()) plan.Add(reader.GetString(0));
        Assert.Contains(plan, line => line.Contains("using ixd_product_name", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.Contains("Sort", StringComparison.Ordinal));
    }

    private async Task<List<string>> NamesAsync(CriteriaContext? context)
    {
        await using var connection = await pg.App.OpenConnectionAsync();
        await using var batch = new NpgsqlBatch(connection);
        if (context is not null) batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(context));
        batch.BatchCommands.Add(new NpgsqlBatchCommand("SELECT name FROM inventory.category ORDER BY name"));
        await using var reader = await batch.ExecuteReaderAsync();
        if (context is not null) await reader.NextResultAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}
