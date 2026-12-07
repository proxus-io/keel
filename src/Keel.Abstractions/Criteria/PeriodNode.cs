namespace Keel.Criteria;

/// <summary>A relative calendar period of <see cref="PeriodNode"/>, resolved per request in the criteria's anchor zone.</summary>
public enum DatePeriod : byte
{
    Today, Yesterday, Tomorrow,
    ThisWeek, LastWeek, NextWeek,
    ThisMonth, LastMonth,
    ThisQuarter, LastQuarter,
    ThisYear, LastYear,
    /// <summary>The last <see cref="PeriodNode.Days"/> calendar days including today.</summary>
    LastNDays,
    /// <summary>The next <see cref="PeriodNode.Days"/> calendar days after today (today excluded).</summary>
    NextNDays,
}

/// <summary>
/// "The member lies in a relative calendar period": <c>{"field":"DueOn","op":"inPeriod","period":"thisWeek"}</c>,
/// <c>{"field":"CreatedAt","op":"inPeriod","period":"lastNDays","days":30}</c>. The period is a token, never a frozen date: it is resolved
/// for every request into a half-open range <c>[start, end)</c> of local calendar days in the anchor zone (the viewer's zone for user
/// requests, the tenant's zone for system sessions) with the anchor's first day of the week. Date members compare with the local dates,
/// DateTime members with the UTC instants of the local midnights (23 / 25 hour days across DST changes are exact). A NULL member is
/// UNKNOWN, like a comparison.
/// </summary>
public sealed record PeriodNode(string Field, DatePeriod Period, int Days = 0) : CriteriaNode
{
    /// <summary>Largest <see cref="Days"/> of <c>lastNDays</c> / <c>nextNDays</c> (about ten years).</summary>
    public const int MaxDays = 3660;

    /// <summary>True for the periods that take <see cref="Days"/>.</summary>
    public static bool TakesDays(DatePeriod period) => period is DatePeriod.LastNDays or DatePeriod.NextNDays;

    /// <summary>The wire name (<c>thisWeek</c>, <c>lastNDays</c>, ...).</summary>
    public static string Name(DatePeriod period) => period switch
    {
        DatePeriod.Today => "today",
        DatePeriod.Yesterday => "yesterday",
        DatePeriod.Tomorrow => "tomorrow",
        DatePeriod.ThisWeek => "thisWeek",
        DatePeriod.LastWeek => "lastWeek",
        DatePeriod.NextWeek => "nextWeek",
        DatePeriod.ThisMonth => "thisMonth",
        DatePeriod.LastMonth => "lastMonth",
        DatePeriod.ThisQuarter => "thisQuarter",
        DatePeriod.LastQuarter => "lastQuarter",
        DatePeriod.ThisYear => "thisYear",
        DatePeriod.LastYear => "lastYear",
        DatePeriod.LastNDays => "lastNDays",
        DatePeriod.NextNDays => "nextNDays",
        _ => throw new ArgumentOutOfRangeException(nameof(period)),
    };

    /// <summary>The period of a wire name; null when unknown (case-sensitive).</summary>
    public static DatePeriod? Parse(string? name) => name switch
    {
        "today" => DatePeriod.Today,
        "yesterday" => DatePeriod.Yesterday,
        "tomorrow" => DatePeriod.Tomorrow,
        "thisWeek" => DatePeriod.ThisWeek,
        "lastWeek" => DatePeriod.LastWeek,
        "nextWeek" => DatePeriod.NextWeek,
        "thisMonth" => DatePeriod.ThisMonth,
        "lastMonth" => DatePeriod.LastMonth,
        "thisQuarter" => DatePeriod.ThisQuarter,
        "lastQuarter" => DatePeriod.LastQuarter,
        "thisYear" => DatePeriod.ThisYear,
        "lastYear" => DatePeriod.LastYear,
        "lastNDays" => DatePeriod.LastNDays,
        "nextNDays" => DatePeriod.NextNDays,
        _ => null,
    };

    /// <summary>Every wire name, in declaration order.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Enum.GetValues<DatePeriod>().Select(Name)];

    /// <summary>Null when the node is well-formed, else the reason (days present exactly for the N-day periods and in 1..<see cref="MaxDays"/>).</summary>
    public string? Problem() => TakesDays(Period)
        ? Days is < 1 or > MaxDays ? $"'days' of '{Name(Period)}' must be an integer from 1 to {MaxDays}." : null
        : Days != 0 ? $"'{Name(Period)}' takes no 'days'." : null;
}
