using System.Globalization;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Runtime.Telemetry;

namespace Keel.Data.ClickHouse;

public sealed partial class ClickHouseExecutor
{
    /// <summary>ClickHouse error codes of a query stopped by <c>max_execution_time</c> (TIMEOUT_EXCEEDED, TOO_SLOW).</summary>
    private static bool IsTimeout(ClickHouseException ex) => ex.Code is 159 or 160;

    /// <summary>
    /// Compiles and runs a series request (<see cref="SqlCompiler.PlanSeries"/>): with a split member first the top keys, then the buckets,
    /// both under the caller's tenant, read predicate and filter, each limited to <paramref name="timeout"/> (ClickHouse
    /// <c>max_execution_time</c>; exceeded ⇒ <see cref="KeelTimeoutException"/>, a 503). Writes the <see cref="SeriesResultWriter"/> JSON.
    /// </summary>
    public async Task WriteSeriesAsync(EntityDescriptor entity, SeriesRequest request, EntityPermissions permissions, CriteriaContext context,
        Utf8JsonWriter writer, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var plan = Compiler.PlanSeries(entity, request, permissions);
        var result = await ReadSeriesAsync(plan, context, timeout, cancellationToken);
        result.Write(writer);
    }

    /// <summary>Runs the statements of <paramref name="plan"/> and returns the collected series (tests and server-side use).</summary>
    public async Task<SeriesResultWriter> ReadSeriesAsync(SeriesPlan plan, CriteriaContext context, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var settings = timeout > TimeSpan.Zero
            ? new Dictionary<string, string>
            {
                ["max_execution_time"] = Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture),
                ["timeout_overflow_mode"] = "throw",
            }
            : null;
        try
        {
            List<TypedValue>? keys = null;
            var truncated = false;
            if (plan.Split is not null)
            {
                keys = [];
                await ReadAsync(Compiler.BuildSeriesKeys(plan, context), context, row =>
                {
                    keys.Add(row.Span[0]);
                    return ValueTask.FromResult(true);
                }, settings, cancellationToken);
                if (keys.Count > plan.Top)
                {
                    truncated = true;
                    keys.RemoveRange(plan.Top, keys.Count - plan.Top);
                }
                if (keys.Count == 0) return new SeriesResultWriter(plan, keys);
            }
            var result = new SeriesResultWriter(plan, keys, truncated);
            await ReadAsync(Compiler.BuildSeries(plan, context, keys), context, row =>
            {
                result.Add(row.Span);
                return ValueTask.FromResult(true);
            }, settings, cancellationToken);
            return result;
        }
        catch (ClickHouseException ex) when (IsTimeout(ex))
        {
            throw new KeelTimeoutException(ex);
        }
    }
}
