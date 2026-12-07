using Keel.Criteria;

namespace Keel.Runtime.Json;

public static partial class CriteriaJson
{
    private const int PeriodBit = 262144, DaysBit = 524288;

    /// <summary><c>{"field":"DueOn","op":"inPeriod","period":"thisWeek"}</c>; <c>lastNDays</c> / <c>nextNDays</c> also take <c>"days":n</c>
    /// (1..<see cref="PeriodNode.MaxDays"/>).</summary>
    private static PeriodNode BuildPeriod(string path, int seen, string? field, string? op, string? period, Operand? days)
    {
        if (op != "inPeriod") throw new CriteriaFormatException("'period' and 'days' apply to operator 'inPeriod' only.", path);
        if (field is null) throw new CriteriaFormatException("Missing 'field'.", path);
        if ((seen & ~(16 | 32 | PeriodBit | DaysBit)) != 0)
            throw new CriteriaFormatException("Operator 'inPeriod' allows only 'field', 'op', 'period' and 'days'.", path);
        if (period is null) throw new CriteriaFormatException("Operator 'inPeriod' requires 'period'.", path);
        var p = PeriodNode.Parse(period)
            ?? throw new CriteriaFormatException($"Unknown period '{Truncate(period)}' ({string.Join(", ", PeriodNode.Names)}).", path + ".period");
        var n = 0;
        if (days is { } d && (d.Kind != OperandKind.Number || !int.TryParse(d.Text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out n)))
            throw new CriteriaFormatException($"'days' must be an integer from 1 to {PeriodNode.MaxDays}.", path + ".days");
        if (PeriodNode.TakesDays(p) && days is null)
            throw new CriteriaFormatException($"Period '{period}' requires 'days'.", path);
        var node = new PeriodNode(field, p, n);
        if (node.Problem() is { } problem) throw new CriteriaFormatException(problem, path + ".days");
        return node;
    }
}
