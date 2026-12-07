namespace Keel.Runtime.Tests;

internal static class SqlAssert
{
    public const string T = "11111111-1111-1111-1111-111111111111";
    public const string U = "33333333-3333-3333-3333-333333333333";
    public const string K = "44444444-4444-4444-4444-444444444444";
    public static readonly Guid Key = Guid.Parse(K);

    /// <summary>Asserts the exact SQL text and the typed parameters ("p1:Guid=..." in creation order).</summary>
    public static void Golden(SqlCommandSpec spec, string sql, params string[] parameters)
    {
        Assert.Equal(sql, spec.Sql);
        Assert.Equal(parameters, spec.Parameters.Select(p => $"{p.Name}:{p.DataType}={p.Value}"));
        Assert.Equal(Enumerable.Range(1, spec.Parameters.Count), spec.Parameters.Select(p => p.Ordinal));
    }

    public static string Columns(SqlCommandSpec spec) =>
        string.Join(", ", spec.Columns.Select(c => c.Name + (c.IsInternal ? "*" : "") + ":" + c.DataType));
}
