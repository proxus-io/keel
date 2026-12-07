using System.Buffers.Text;

namespace Keel.Runtime.Tests;

/// <summary>Keyset cursors are opaque, authenticated and bound to (entity, filter, sort, tenant).</summary>
public sealed class CursorTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityPermissions Sales = As(P, SampleRoles.Sales);
    private static readonly QueryRequest Base = new() { Filter = Crit.Gt("Price", Operand.Of(1)), Sort = [new("Name")] };

    private static string Cursor() =>
        Postgres.BuildRows(P, Base, Sales, Context).Page!.CreateCursor([TypedValue.String("Drill"), TypedValue.Guid(SqlAssert.Key)]);

    private static QueryRequest With(string cursor, CriteriaNode? filter = null, IReadOnlyList<SortSpec>? sort = null) =>
        new() { Filter = filter ?? Base.Filter, Sort = sort ?? Base.Sort, After = cursor };

    private static void Rejected(Action action) =>
        Assert.Equal("Invalid or expired cursor.", Assert.Throws<KeelQueryException>(action).Message);

    [Fact]
    public void ValidCursor_IsAccepted_AndOpaque()
    {
        var cursor = Cursor();
        Assert.DoesNotContain("Drill", cursor);
        Assert.Matches("^[A-Za-z0-9_-]+$", cursor);
        var spec = Postgres.BuildRows(P, With(cursor), Sales, Context);
        Assert.Contains("""t."name" > $3""", spec.Sql);
    }

    [Fact]
    public void Tampering_IsRejected()
    {
        var bytes = Base64Url.DecodeFromChars(Cursor());
        for (var i = 0; i < bytes.Length; i++)
        {
            var copy = (byte[])bytes.Clone();
            copy[i] ^= 0x01;
            Rejected(() => Postgres.BuildRows(P, With(Base64Url.EncodeToString(copy)), Sales, Context));
        }
        Rejected(() => Postgres.BuildRows(P, With(Base64Url.EncodeToString(bytes[..^1])), Sales, Context));
        Rejected(() => Postgres.BuildRows(P, With(Base64Url.EncodeToString([.. bytes, 0])), Sales, Context));
        Rejected(() => Postgres.BuildRows(P, With("not a cursor!"), Sales, Context));
        Rejected(() => Postgres.BuildRows(P, With(""), Sales, Context));
    }

    [Fact]
    public void Replay_OnDifferentQuery_IsRejected()
    {
        var cursor = Cursor();
        Rejected(() => Postgres.BuildRows(P, With(cursor, filter: Crit.Gt("Price", Operand.Of(2))), Sales, Context));
        Rejected(() => Postgres.BuildRows(P, With(cursor, sort: [new("Name", true)]), Sales, Context));
        Rejected(() => Postgres.BuildRows(P, With(cursor, sort: [new("Sku")]), Sales, Context));
        Rejected(() => Postgres.BuildRows(Customer.Descriptor, new QueryRequest { Sort = [new("Name")], After = cursor }, As(Customer.Descriptor, SampleRoles.Sales), Context));
        Rejected(() => Postgres.BuildRows(P, With(cursor), Sales, Context with { TenantId = OtherTenant }));
    }

    [Fact]
    public void ForeignKey_IsRejected()
    {
        var other = new SqlCompiler(Registry, PostgresDialect.Instance, new SqlCompilerOptions { CursorKey = new byte[32] });
        Rejected(() => other.BuildRows(P, With(Cursor()), Sales, Context));
        Assert.Throws<ArgumentException>(() => new SqlCompiler(Registry, PostgresDialect.Instance, new SqlCompilerOptions { CursorKey = new byte[16] }));
    }

    [Fact]
    public void Cursor_RoundTripsAllTypes()
    {
        var codec = new KeysetCursorCodec(CursorKey);
        var binding = new byte[] { 1, 2, 3 };
        TypedValue[] values =
        [
            TypedValue.String("é€😀"), TypedValue.Int32(-5), TypedValue.Int64(long.MinValue), TypedValue.Decimal(-1234.5678m),
            TypedValue.Double(Math.PI), TypedValue.Boolean(true), TypedValue.Guid(SqlAssert.Key), TypedValue.DateTime(Now),
            TypedValue.Date(new DateOnly(2026, 2, 28)), TypedValue.Enum(2), TypedValue.Json("{}"), TypedValue.Null(DataType.Int32),
        ];
        var expected = values.Select(v => (v.Type, true)).ToArray();
        Assert.Equal(values, codec.Decode(codec.Encode(binding, values), binding, expected));
        // Wrong expected type or nullability ⇒ rejected.
        var wrong = (((DataType, bool)[])expected.Clone());
        wrong[1] = (DataType.Int64, true);
        Assert.Throws<KeelQueryException>(() => codec.Decode(codec.Encode(binding, values), binding, wrong));
        var notNull = (((DataType, bool)[])expected.Clone());
        notNull[^1] = (DataType.Int32, false);
        Assert.Throws<KeelQueryException>(() => codec.Decode(codec.Encode(binding, values), binding, notNull));
    }
}
