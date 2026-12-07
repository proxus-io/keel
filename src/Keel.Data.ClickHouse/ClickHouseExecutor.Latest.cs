using System.Globalization;
using Keel.Runtime;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

public sealed partial class ClickHouseExecutor
{
    /// <summary>
    /// Runs a read statement (e.g. <see cref="SqlCompiler.BuildLatest"/>) under the request tenant, limited to <paramref name="timeout"/>
    /// (ClickHouse <c>max_execution_time</c>; exceeded ⇒ <see cref="KeelTimeoutException"/>, a 503), and returns its rows.
    /// </summary>
    public async Task<List<TypedValue[]>> ReadRowsAsync(SqlCommandSpec spec, CriteriaContext context, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var settings = timeout > TimeSpan.Zero
            ? new Dictionary<string, string>
            {
                ["max_execution_time"] = Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture),
                ["timeout_overflow_mode"] = "throw",
            }
            : null;
        var rows = new List<TypedValue[]>();
        try
        {
            await ReadAsync(spec, context, row =>
            {
                rows.Add(row.ToArray());
                return ValueTask.FromResult(true);
            }, settings, cancellationToken);
        }
        catch (ClickHouseException ex) when (IsTimeout(ex))
        {
            throw new KeelTimeoutException(ex);
        }
        return rows;
    }
}
