using Keel.Logic;
using Keel.Runtime.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Tests;

/// <summary>Configuration of the statement timeout, cancellation tokens of logic contexts and the SQL verb of statement spans.</summary>
public sealed class TimeoutContextAndSpanTests
{
    private static KeelOptions Read(string? value) => KeelOptions.FromConfiguration(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Keel:Database:StatementTimeout"] = value }).Build());

    [Fact]
    public void StatementTimeout_DefaultsTo30s_AndAcceptsSecondsOrTimeSpan()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), Read(null).StatementTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), Read("5").StatementTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), Read("1.5").StatementTimeout);
        Assert.Equal(TimeSpan.FromMinutes(2), Read("00:02:00").StatementTimeout);
        Assert.Equal(TimeSpan.Zero, Read("0").StatementTimeout);
        Assert.Throws<InvalidOperationException>(() => Read("-1"));
        Assert.Throws<InvalidOperationException>(() => Read("soon"));
    }

    [Fact]
    public void LogicContexts_CarryTheCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        IKeelSession session = null!;
        Assert.Equal(cts.Token, new LogicContext(session, null, cts.Token).Aborted);
        Assert.Equal(cts.Token, new SaveContext(session, null, true, [], cts.Token).Aborted);
        Assert.Equal(cts.Token, new DeleteContext(session, null, cts.Token).Aborted);
        Assert.Equal(cts.Token, new ValidateContext(session, null, false, [], cts.Token).Aborted);
        // Source compatible: the token is optional.
        Assert.Equal(CancellationToken.None, new SaveContext(session, null, true, []).Aborted);
    }

    [Theory]
    [InlineData("SELECT \"t\".\"name\" FROM x WHERE a = $2", "SELECT")]
    [InlineData("  insert into t values ($1)", "INSERT")]
    [InlineData("WITH c AS (SELECT 1) SELECT * FROM c", "WITH")]
    [InlineData("UPDATE t SET a = $2", "UPDATE")]
    [InlineData("DELETE FROM t", "DELETE")]
    [InlineData("'secret' OR 1=1", "SQL")]
    [InlineData("", "SQL")]
    public void StatementSpanName_IsOnlyTheVerb(string sql, string verb) => Assert.Equal(verb, KeelInstrumentation.Verb(sql));
}
