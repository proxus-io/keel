using System.Globalization;
using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>An [Alarm] rule. Member indexes are -1 when unused; High / Low are null when unset; Scope* name the scope entity like
/// <see cref="TrendChartModel"/> (ScopeClass null = the declaring entity itself).</summary>
internal sealed record AlarmModel(string Name, string Caption, int Condition, int Severity, string? Message, EquatableArray<string> Roles,
    int Member, double? High, double? Low, double Deadband, int OnDelaySeconds, int BucketSeconds, int Aggregate, int StaleSeconds,
    int StaleReference, int Scope, string? ScopeModule, string? ScopeClass, string? Criteria)
{
    /// <summary>[Alarm(Calendar = AlarmCalendar.WorkingTime)]: 1; 0 = always.</summary>
    public int Calendar { get; init; }
    /// <summary>[Alarm(Shifts = [..])]: shift names.</summary>
    public EquatableArray<string> Shifts { get; init; } = EquatableArray<string>.Empty;
}

/// <summary>
/// <c>[Alarm(name, condition)]</c> rules. Problems are KEEL045 "Invalid alarm rule":
/// <list type="number">
/// <item>the attribute on a [ParametersObject]; the name is not a C# identifier or declared twice;</item>
/// <item>telemetry: <c>Criteria</c> condition or a <c>Criteria</c> value; <c>Scope</c> / <c>ScopeEntity</c> missing, <c>Scope</c> not a Guid
/// member, <c>ScopeEntity</c> not an [Entity] class (of a [KeelModule] assembly); <c>Member</c> missing (except NoData), unknown or not
/// numeric; limits missing for the condition, not finite, or <c>Low</c> ≥ <c>High</c>; a negative <c>Deadband</c>; <c>OnDelaySeconds</c>
/// outside 0..86400, <c>BucketSeconds</c> outside 10..3600, <c>Aggregate</c> not Avg / Min / Max / Last; NoData without
/// <c>StaleSeconds</c> in 60..604800 (or with a Member or limits);</item>
/// <item>entities: a condition other than <c>Criteria</c>, a missing or invalid criteria JSON, or telemetry-only settings;</item>
/// <item>a message longer than 300 characters, with control characters or an unknown <c>{placeholder}</c>; a caption over 100 characters;
/// an empty, too long (100) or repeated role name.</item>
/// </list>
/// </summary>
internal static class AlarmParser
{
    public const int MaxMessageLength = 300, MaxCaptionLength = 100, MaxRoleLength = 100;
    private const int Above = 0, Below = 1, Outside = 2, Rate = 3, NoData = 4, CriteriaCondition = 5;
    private static readonly string[] TelemetryPlaceholders = ["value", "threshold", "low", "high", "scope"];

    public static EquatableArray<AlarmModel> Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, int timeIndex,
        LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var attributes = type.FindAttributes(KnownNames.AlarmAttribute).ToList();
        if (attributes.Count == 0) return EquatableArray<AlarmModel>.Empty;
        void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAlarm, location, type.Name, reason));
        if (kind is not (ModelKind.Entity or ModelKind.Telemetry))
        {
            Report("[Alarm] applies to [Entity] and [Telemetry] classes only");
            return EquatableArray<AlarmModel>.Empty;
        }
        var telemetry = kind == ModelKind.Telemetry;
        var rules = new List<AlarmModel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in attributes)
        {
            var name = a.GetConstructorString(0) ?? "";
            if (!SyntaxFacts.IsValidIdentifier(name)) { Report($"alarm name '{name}' must be a C# identifier"); continue; }
            if (!names.Add(name)) { Report($"alarm '{name}' is declared twice"); continue; }
            void Fail(string reason) => Report($"alarm '{name}': {reason}");
            var errors = diagnostics.Count;
            var condition = a.ConstructorArguments.Length > 1 && a.ConstructorArguments[1].Value is { } c
                ? Convert.ToInt32(c, CultureInfo.InvariantCulture) : -1;
            if (condition is < Above or > CriteriaCondition) { Fail("unknown condition"); continue; }
            var severity = a.TryGetNamedArgument("Severity", out var sv) && sv.Value is { } s ? Convert.ToInt32(s, CultureInfo.InvariantCulture) : 1;
            if (severity is < 0 or > 2) Fail("Severity must be Info, Warning or Critical");
            var caption = a.GetNamedString("Caption") ?? ToWords(name);
            if (caption.Length is 0 or > MaxCaptionLength || caption.Any(char.IsControl))
                Fail($"Caption must be 1..{MaxCaptionLength} characters without control characters");
            var roles = a.GetNamedStringArray("Roles");
            if (roles.Any(r => r is not { Length: > 0 and <= MaxRoleLength } || r.Any(char.IsControl)))
                Fail($"every role name must be 1..{MaxRoleLength} printable characters");
            else if (roles.Distinct(StringComparer.Ordinal).Count() != roles.Length) Fail("a role is listed twice");

            var high = Double(a, "High");
            var low = Double(a, "Low");
            var deadband = Double(a, "Deadband") ?? 0;
            var onDelay = a.GetNamedInt("OnDelaySeconds", 0);
            var bucket = a.GetNamedInt("BucketSeconds", 60);
            var aggregate = a.TryGetNamedArgument("Aggregate", out var ag) && ag.Value is { } av ? Convert.ToInt32(av, CultureInfo.InvariantCulture) : 0;
            var stale = a.GetNamedInt("StaleSeconds", 0);
            var staleReference = a.TryGetNamedArgument("StaleReference", out var sr) && sr.Value is { } srv
                ? Convert.ToInt32(srv, CultureInfo.InvariantCulture) : 0;
            var memberName = a.GetNamedString("Member");
            var criteria = a.GetNamedString("Criteria");
            var scopeName = a.GetNamedString("Scope");
            var scopeType = a.TryGetNamedArgument("ScopeEntity", out var st) ? st.Value as INamedTypeSymbol : null;
            var member = -1;
            var scope = -1;
            string? scopeModule = null, scopeClass = null;
            List<string> placeholders;

            if (telemetry)
            {
                if (condition == CriteriaCondition) Fail("Criteria rules apply to [Entity] classes; telemetry rules use Above, Below, OutsideRange, RateOfChange or NoData");
                if (criteria is not null) Fail("Criteria applies to [Entity] classes only");
                if (scopeName is null || scopeType is null) Fail("telemetry alarms need Scope and ScopeEntity (the object an alarm is about)");
                else
                {
                    scope = members.FindIndex(m => m.Name == scopeName);
                    if (scope < 0 || members[scope].Kind != ClrKind.Guid) Fail($"Scope '{scopeName}' must be a Guid member");
                    if (!scopeType.HasAttribute(KnownNames.EntityAttribute)) Fail($"ScopeEntity '{scopeType.FullName()}' is not an [Entity] class");
                    else if (SymbolEqualityComparer.Default.Equals(scopeType.ContainingAssembly, type.ContainingAssembly)) scopeClass = scopeType.Name;
                    else if (scopeType.ContainingAssembly.GetModuleName() is { } module) (scopeModule, scopeClass) = (module, scopeType.Name);
                    else Fail($"ScopeEntity '{scopeType.FullName()}' is declared in an assembly without [assembly: KeelModule]");
                }
                if (condition == NoData)
                {
                    if (memberName is not null || high is not null || low is not null) Fail("NoData rules take no Member, High or Low");
                    if (stale is < 60 or > 604_800) Fail("NoData rules need StaleSeconds in 60..604800");
                }
                else
                {
                    if (stale != 0) Fail("StaleSeconds applies to NoData rules only");
                    member = memberName is null ? -1 : members.FindIndex(m => m.Name == memberName);
                    if (memberName is null) Fail("Member is required");
                    else if (member < 0 || member == timeIndex) Fail($"Member '{memberName}' is not a stored member other than the time member");
                    else if (members[member].Kind is not (ClrKind.Int32 or ClrKind.Int64 or ClrKind.Decimal or ClrKind.Double))
                        Fail($"Member '{memberName}' is not numeric (int, long, decimal or double)");
                    var needHigh = condition is Above or Outside or Rate;
                    var needLow = condition is Below or Outside;
                    if (needHigh != (high is not null) || needLow != (low is not null))
                        Fail(condition switch
                        {
                            Above => "Above rules need High (and no Low)",
                            Below => "Below rules need Low (and no High)",
                            Rate => "RateOfChange rules need High (the change per minute) and no Low",
                            _ => "OutsideRange rules need Low and High",
                        });
                    if ((high is { } h && (double.IsInfinity(h))) || (low is { } l && double.IsInfinity(l))) Fail("limits must be finite");
                    else if (high is { } hi && low is { } lo && lo >= hi) Fail("Low must be below High");
                    if (condition == Rate && high is <= 0) Fail("the RateOfChange limit (High) must be positive");
                }
                if (deadband < 0 || double.IsNaN(deadband) || double.IsInfinity(deadband)) Fail("Deadband must be a finite number ≥ 0");
                if (onDelay is < 0 or > 86_400) Fail("OnDelaySeconds must be 0..86400");
                if (bucket is < 10 or > 3600) Fail("BucketSeconds must be 10..3600");
                if (aggregate is not (0 or 1 or 2 or 5)) Fail("Aggregate must be Avg, Min, Max or Last");
                placeholders = [.. TelemetryPlaceholders];
            }
            else
            {
                if (condition != CriteriaCondition) Fail("[Entity] alarms use AlarmCondition.Criteria (threshold rules apply to [Telemetry] classes)");
                if (criteria is null) Fail("Criteria is required");
                else if (CriteriaCheck.Validate(criteria, LogicParser.FieldsOf(type)) is { } error) Fail("Criteria is invalid: " + error);
                if (memberName is not null || high is not null || low is not null || a.TryGetNamedArgument("Deadband", out _)
                    || a.TryGetNamedArgument("OnDelaySeconds", out _) || a.TryGetNamedArgument("BucketSeconds", out _)
                    || a.TryGetNamedArgument("Aggregate", out _) || a.TryGetNamedArgument("StaleSeconds", out _)
                    || a.TryGetNamedArgument("StaleReference", out _) || scopeName is not null || scopeType is not null)
                    Fail("Member, limits, Deadband, OnDelaySeconds, BucketSeconds, Aggregate, StaleSeconds, Scope and ScopeEntity apply to telemetry alarms only");
                placeholders = ["scope", .. members.Where(m => m.Kind != ClrKind.Json && !m.IsFile).Select(m => m.Name)];
            }

            var message = a.GetNamedString("Message");
            if (message is not null)
            {
                if (message.Length is 0 or > MaxMessageLength || message.Any(char.IsControl))
                    Fail($"Message must be 1..{MaxMessageLength} characters without control characters");
                else if (UnknownPlaceholder(message, placeholders) is { } unknown) Fail($"Message placeholder '{{{unknown}}}' is unknown");
            }
            var calendar = a.TryGetNamedArgument("Calendar", out var cal) && cal.Value is { } cv ? Convert.ToInt32(cv, CultureInfo.InvariantCulture) : 0;
            var shifts = a.GetNamedStringArray("Shifts");
            if (calendar != 0 || shifts.Length > 0)
            {
                if (!telemetry) Fail("Calendar and Shifts apply to telemetry alarms only");
                else if (scopeType is not null && BusinessZoneParser.ZoneOf(scopeType) is null)
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.NotATimeZone, location, type.Name,
                        $"alarm '{name}' uses Calendar or Shifts, but ScopeEntity '{scopeType.Name}' has no business zone"));
                if (shifts.Any(x => !BusinessZoneParser.IsCalendarName(x)) || shifts.Distinct().Count() != shifts.Length)
                    Fail("Shifts must be distinct shift names (1-64 characters: a letter, then letters, digits, '_' or '-')");
            }
            if (diagnostics.Count > errors) continue;
            rules.Add(new AlarmModel(name, caption, condition, severity, message, roles.ToEquatableArray(), member, high, low, deadband, onDelay,
                bucket, aggregate, stale, staleReference, scope, scopeModule, scopeClass, criteria)
            {
                Calendar = calendar == 0 ? 0 : 1,
                Shifts = shifts.ToEquatableArray(),
            });
        }
        return rules.ToEquatableArray();
    }

    private static double? Double(AttributeData a, string name) =>
        a.TryGetNamedArgument(name, out var v) && v.Value is { } x ? Convert.ToDouble(x, CultureInfo.InvariantCulture) : null;

    /// <summary>The first <c>{name}</c> not in <paramref name="known"/>, or null.</summary>
    private static string? UnknownPlaceholder(string template, List<string> known)
    {
        var i = 0;
        while ((i = template.IndexOf('{', i)) >= 0)
        {
            var close = template.IndexOf('}', i + 1);
            if (close < 0) return template.Substring(i + 1);
            var name = template.Substring(i + 1, close - i - 1);
            if (!known.Contains(name)) return name;
            i = close + 1;
        }
        return null;
    }

    private static readonly string[] Conditions = ["Above", "Below", "OutsideRange", "RateOfChange", "NoData", "Criteria"];
    private static readonly string[] Severities = ["Info", "Warning", "Critical"];
    private static readonly string[] Aggregates = ["Avg", "Min", "Max", "Sum", "Count", "Last"];
    private static readonly string[] StaleReferences = ["WallClock", "Fleet"];

    public static void Emit(SourceBuilder w, EntityModel model)
    {
        w.Line("Alarms =");
        w.Open("[");
        foreach (var r in model.Alarms)
        {
            var scope = r.ScopeClass is null ? model.Id : (r.ScopeModule ?? model.Module) + "." + r.ScopeClass;
            w.Line($"new global::Keel.Metadata.AlarmRuleDescriptor {{ Id = {Literal(model.Id + "." + r.Name)}, Name = {Literal(r.Name)}, " +
                $"EntityId = {Literal(model.Id)}, Caption = {Literal(r.Caption)}, Condition = global::Keel.AlarmCondition.{Conditions[r.Condition]}, " +
                $"Severity = global::Keel.AlarmSeverity.{Severities[r.Severity]}, Message = {Literal(r.Message)}, " +
                $"Roles = [{string.Join(", ", r.Roles.Select(x => Literal(x)))}], Member = {Literal(r.Member)}, " +
                $"High = {Number(r.High)}, Low = {Number(r.Low)}, Deadband = {Number(r.Deadband)}, OnDelaySeconds = {Literal(r.OnDelaySeconds)}, " +
                $"BucketSeconds = {Literal(r.BucketSeconds)}, Aggregate = global::Keel.TrendAggregate.{Aggregates[r.Aggregate]}, " +
                $"StaleSeconds = {Literal(r.StaleSeconds)}, StaleReference = global::Keel.AlarmStaleReference.{StaleReferences[r.StaleReference]}, " +
                $"Scope = {Literal(r.Scope)}, ScopeEntityId = {Literal(scope)}, Criteria = {Literal(r.Criteria)}" +
                (r.Calendar == 0 ? "" : ", Calendar = global::Keel.AlarmCalendar.WorkingTime") +
                (r.Shifts.IsEmpty ? "" : $", Shifts = [{string.Join(", ", r.Shifts.Select(x => Literal(x)))}]") + " },");
        }
        w.Close("],");
    }

    private static string Number(double? value) => value is { } v ? v.ToString("R", CultureInfo.InvariantCulture) + "d" : "null";
}
