using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Live;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Live;

/// <summary>
/// One accepted live telemetry subscription of a stream (<c>LiveSubscription</c> item of <c>PUT /api/live/subscriptions</c>), compiled
/// for the caller: its coalescer, tick interval and one <see cref="TelemetryMatcher"/> per (source telemetry entity, series). Values reach
/// the coalescer only through the matchers, which apply the caller's row-level read predicate and the subscription's filter in memory.
/// </summary>
public sealed class TelemetryInterest
{
    internal TelemetryInterest(LiveSubscription connection, string key, string signature, TelemetryLiveMode mode, double maxHz,
        IReadOnlyList<TelemetryMatcher> matchers, CriteriaContext context)
    {
        Connection = connection;
        Key = key;
        Signature = signature;
        IntervalMs = Math.Max(100, (long)Math.Round(1000 / maxHz));
        Matchers = matchers;
        Context = context;
        Coalescer = new TelemetryCoalescer(key, mode);
    }

    public LiveSubscription Connection { get; }
    public string Key { get; }
    /// <summary>Canonical text of the request item: a re-sent identical item keeps this instance (its sequence numbers continue).</summary>
    public string Signature { get; }
    public long IntervalMs { get; }
    public IReadOnlyList<TelemetryMatcher> Matchers { get; }
    public TelemetryCoalescer Coalescer { get; }
    internal CriteriaContext Context { get; }
    /// <summary>The caller's permissions the matchers were compiled with (an item is only reused under the same permissions).</summary>
    public EffectivePermissions? Permissions { get; init; }
    internal long NextDue { get; set; }
}

/// <summary>
/// Extracts one subscription's values from rows of one telemetry entity: <see cref="Permission"/> (the caller's read predicate, already
/// known to be evaluable in memory) and <see cref="Filter"/> (the subscription's own filter, user mode) must both be TRUE; an object
/// series matcher also needs the row's key among <see cref="Ids"/> and its tag equal to <see cref="Tag"/>. Each output becomes the field
/// <c>name</c>, or <c>name|key</c> with a split member (<c>splitBy</c>; for object series the object id).
/// </summary>
public sealed class TelemetryMatcher
{
    public required EntityDescriptor Source { get; init; }
    /// <summary>Null when every row is readable.</summary>
    public CriteriaNode? Permission { get; init; }
    public CriteriaNode? Filter { get; init; }
    public EntityPermissions? FilterPermissions { get; init; }
    public IReadOnlyList<(int Index, string Name)> Outputs { get; init; } = [];
    /// <summary>Member whose value suffixes field names (<c>-1</c> = none).</summary>
    public int Split { get; init; } = -1;
    /// <summary>Object series: the rows' key member must hold one of these ids (the readable ids checked at subscribe time).</summary>
    public IReadOnlySet<Guid>? Ids { get; init; }
    public int TagIndex { get; init; } = -1;
    public Keel.Runtime.Query.TypedValue Tag { get; init; }

    internal bool NeedsObjects => Permission is not null || Filter is not null;

    /// <summary>Feeds the values of <paramref name="row"/> (time <paramref name="time"/>) to <paramref name="coalescer"/> when the row
    /// passes. <paramref name="objects"/> is the row in the row value convention (only read when a predicate exists).</summary>
    internal void Apply(Keel.Runtime.Query.TypedValue[] row, Func<object?[]> objects, long time, TelemetryCoalescer coalescer,
        CriteriaEvaluator? evaluator)
    {
        if (TagIndex >= 0 && row[TagIndex] != Tag) return;
        string? suffix = null;
        if (Ids is not null)
        {
            var key = row[Split];
            if (key.IsNull || !Ids.Contains(key.AsGuid)) return;
        }
        if (NeedsObjects)
        {
            if (evaluator is null) return;
            try
            {
                var values = objects();
                if (Permission is not null && !evaluator.Matches(Source, Permission, values)) return;
                if (Filter is not null && !evaluator.Matches(Source, Filter, values, FilterPermissions)) return;
            }
            catch (KeelQueryException)
            {
                return; // fail closed: never deliver a value whose visibility could not be decided
            }
        }
        if (Split >= 0)
        {
            var s = row[Split];
            suffix = s.IsNull ? "" : SplitKey(Source.Members[Split], s);
        }
        foreach (var (index, name) in Outputs)
        {
            var v = row[index];
            coalescer.Add(time, suffix is null ? name : name + "|" + suffix, Number(v));
        }
    }

    /// <summary>The numeric value of a member (booleans as 0 / 1); null for NULL and non-numeric types.</summary>
    public static double? Number(Keel.Runtime.Query.TypedValue v) => v.IsNull ? null : v.Type switch
    {
        DataType.Int32 => v.AsInt32,
        DataType.Int64 => v.AsInt64,
        DataType.Decimal => (double)v.AsDecimal,
        DataType.Double => v.AsDouble,
        DataType.Boolean => v.AsBoolean ? 1 : 0,
        _ => null,
    };

    public static bool IsNumeric(DataType type) => type is DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double or DataType.Boolean;

    /// <summary>The split key of a value: GUIDs as <c>D</c>, enums by member name, everything else invariant.</summary>
    public static string SplitKey(MemberDescriptor member, Keel.Runtime.Query.TypedValue value)
    {
        if (value.Type == DataType.Enum)
            foreach (var e in member.EnumValues)
                if (e.Value == value.AsInt32) return e.Name;
        return value.ToString();
    }
}
