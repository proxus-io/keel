using System.Globalization;
using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>A [Kanban] board: member indexes, WIP limits as (enum value, limit).</summary>
internal sealed record KanbanModel(string Name, string? Caption, int Member, EquatableArray<int> CardMembers,
    EquatableArray<KanbanWipModel> WipLimits, bool Default);

internal sealed record KanbanWipModel(long Value, int Limit);

/// <summary>
/// <c>[Kanban(member)]</c> boards. Problems are KEEL042 "Invalid kanban board":
/// <list type="number">
/// <item>the attribute on a telemetry class or a [ParametersObject];</item>
/// <item>the name is not a C# identifier, or two boards share it;</item>
/// <item>the member is not a stored, non-nullable enum member, or it is not filterable and groupable;</item>
/// <item>more than four card members, an unknown or repeated card member, the grouping member itself, or a json / file member;</item>
/// <item>a WIP limit that is not <c>"EnumValue:limit"</c>, names an unknown or repeated value, or a limit outside 1..10000;</item>
/// <item>more than one board with <c>Default = true</c>.</item>
/// </list>
/// </summary>
internal static class KanbanParser
{
    private const int MaxCardMembers = 4;
    private const int MaxWipLimit = 10_000;

    public static EquatableArray<KanbanModel> Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        var attributes = type.FindAttributes(KnownNames.KanbanAttribute).ToList();
        if (attributes.Count == 0) return EquatableArray<KanbanModel>.Empty;
        void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidKanban, location, type.Name, reason));
        if (kind != ModelKind.Entity)
        {
            Report("[Kanban] applies to stored entities only (not telemetry or parameters objects)");
            return EquatableArray<KanbanModel>.Empty;
        }

        var boards = new List<KanbanModel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var defaults = 0;
        foreach (var a in attributes)
        {
            var memberName = a.GetConstructorString(0) ?? "";
            var name = a.GetNamedString("Name") ?? memberName;
            if (!SyntaxFacts.IsValidIdentifier(name)) { Report($"board name '{name}' must be a C# identifier"); continue; }
            if (!names.Add(name)) { Report($"board '{name}' is declared twice"); continue; }
            var errors = diagnostics.Count;

            var index = members.FindIndex(m => m.Name == memberName);
            MemberModel? member = index >= 0 ? members[index] : null;
            if (member is null) Report($"board '{name}': '{memberName}' is not a stored member");
            else if (member.Kind != ClrKind.Enum || member.IsNullable)
                Report($"board '{name}': member '{memberName}' must be a non-nullable enum member (one column per value)");
            else if (!member.Filterable || !member.Groupable)
                Report($"board '{name}': member '{memberName}' must be filterable and groupable (columns are queried and counted by it)");

            var cards = new List<int>();
            var cardNames = a.GetNamedStringArray("CardMembers");
            if (cardNames.Length > MaxCardMembers) Report($"board '{name}': at most {MaxCardMembers} card members");
            foreach (var cardName in cardNames)
            {
                var i = members.FindIndex(m => m.Name == cardName);
                if (i < 0) Report($"board '{name}': card member '{cardName}' is not a stored member");
                else if (i == index) Report($"board '{name}': card member '{cardName}' is the grouping member");
                else if (cards.Contains(i)) Report($"board '{name}': card member '{cardName}' is listed twice");
                else if (members[i].Kind == ClrKind.Json || members[i].IsFile) Report($"board '{name}': card member '{cardName}' cannot be a json or file member");
                else cards.Add(i);
            }

            var limits = new List<KanbanWipModel>();
            foreach (var spec in a.GetNamedStringArray("WipLimits"))
            {
                var colon = spec.IndexOf(':');
                var valueName = colon > 0 ? spec.Substring(0, colon).Trim() : "";
                var value = member?.EnumValues.FirstOrDefault(v => v.Name == valueName);
                if (colon <= 0 || !int.TryParse(spec.Substring(colon + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var limit))
                    Report($"board '{name}': WIP limit '{spec}' must be \"EnumValue:limit\"");
                else if (member is null) continue;
                else if (value is null) Report($"board '{name}': WIP limit '{spec}' names no value of '{member.Name}'");
                else if (limits.Any(l => l.Value == value.Value)) Report($"board '{name}': WIP limit of '{valueName}' is set twice");
                else if (limit is < 1 or > MaxWipLimit) Report($"board '{name}': WIP limit of '{valueName}' must be between 1 and {MaxWipLimit}");
                else limits.Add(new KanbanWipModel(value.Value, limit));
            }

            var isDefault = a.GetNamedBool("Default", false);
            if (isDefault && ++defaults > 1) Report($"board '{name}': only one board can be the Default");
            if (diagnostics.Count > errors || member is null) continue;
            boards.Add(new KanbanModel(name, a.GetNamedString("Caption"), index, cards.ToEquatableArray(),
                limits.ToEquatableArray(), isDefault));
        }
        return boards.ToEquatableArray();
    }

    public static void Emit(SourceBuilder w, EntityModel model)
    {
        w.Line("Kanbans =");
        w.Open("[");
        foreach (var k in model.Kanbans)
        {
            var limits = string.Join(", ", k.WipLimits.Select(l => $"new global::Keel.Metadata.KanbanWipLimit({Literal(l.Value)}, {Literal(l.Limit)})"));
            w.Line($"new global::Keel.Metadata.KanbanDescriptor {{ Name = {Literal(k.Name)}, Caption = {Literal(k.Caption)}, " +
                $"Member = {Literal(k.Member)}, CardMembers = [{string.Join(", ", k.CardMembers.Select(Literal))}], WipLimits = [{limits}], " +
                $"Default = {Literal(k.Default)} }},");
        }
        w.Close("],");
    }
}
