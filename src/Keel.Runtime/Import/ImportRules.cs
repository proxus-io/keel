using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Import;

/// <summary>What an import may do with a member for the caller.</summary>
[Flags]
public enum ImportAccess : byte { None = 0, Create = 1, Write = 2, Both = Create | Write }

/// <summary>How a reference column's cells are matched to target objects.</summary>
public enum ReferenceMatch : byte { Display, Key, Id }

/// <summary>
/// Model and permission rules of CSV/XLSX import (pure). An import never widens what a POST / PATCH body may do: eligible members are
/// the ones a body could write (member create / write masks — the state member without <c>$setState</c> and other owned members are
/// excluded by them), minus what import never maps ([Importable(false)], the key, ReadOnly, [File], Json; calculated members are not
/// stored members at all).
/// </summary>
public static class ImportRules
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModelRegistry, HashSet<string>> Parts = new();

    /// <summary>A stored entity with import (not <c>[Importable(false)]</c>, not the element of an aggregated collection).</summary>
    public static bool IsImportable(ModelRegistry registry, EntityDescriptor e) =>
        e.Kind == EntityKind.Entity && e.Importable && e.Key is not null && e.Type is not null && !AggregatedParts(registry).Contains(e.Id);

    /// <summary>A member an import can ever map (before permissions); auto-numbered members belong to the server numbering.</summary>
    public static bool IsEligible(MemberDescriptor m) =>
        m.Importable && !m.IsKey && !m.ReadOnly && m.AutoNumber is null && m.File is null && m.DataType != DataType.Json;

    /// <summary>Create and / or write access of the caller to an eligible member (None for ineligible members).</summary>
    public static ImportAccess Access(EntityPermissions p, MemberDescriptor m)
    {
        if (!IsEligible(m)) return ImportAccess.None;
        var access = ImportAccess.None;
        if (p.CanCreate && p.CanCreateMember(m.Index)) access |= ImportAccess.Create;
        if (p.CanWrite && p.CanWriteMember(m.Index)) access |= ImportAccess.Write;
        return access;
    }

    /// <summary>
    /// May the caller import into <paramref name="e"/>? Importable, the <c>$import</c> capability (readable, create or write, no
    /// <c>DenyImport</c>) and at least one eligible member the caller may create or write.
    /// </summary>
    public static bool CanImport(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor e)
    {
        if (!IsImportable(registry, e) || !permissions.CanImportCapability(e)) return false;
        var p = permissions.For(e);
        foreach (var m in e.Members)
            if (Access(p, m) != ImportAccess.None) return true;
        return false;
    }

    /// <summary>
    /// Match modes the caller may use for a reference column: <see cref="ReferenceMatch.Display"/> when the target and its display member
    /// are readable (and the display member is not the key), <see cref="ReferenceMatch.Key"/> when the target has a readable
    /// <c>[ImportKey]</c> that is not its key, and always <see cref="ReferenceMatch.Id"/> (the session's reference check gives the same
    /// 400 for missing and unreadable targets).
    /// </summary>
    public static IReadOnlyList<ReferenceMatch> MatchModes(ModelRegistry registry, EffectivePermissions permissions, MemberDescriptor reference)
    {
        if (reference.ReferenceEntityId is not { } targetId || registry.Find(targetId) is not { } target) return [];
        var p = permissions.For(target);
        var modes = new List<ReferenceMatch>(3);
        if (p.CanRead && !target.Display.IsKey && p.CanReadMember(target.DisplayIndex)) modes.Add(ReferenceMatch.Display);
        if (p.CanRead && target.ImportKey is { IsKey: false } key && key.Index != target.DisplayIndex && p.CanReadMember(key.Index))
            modes.Add(ReferenceMatch.Key);
        modes.Add(ReferenceMatch.Id);
        return modes;
    }

    /// <summary>The member matched by <paramref name="mode"/> on the reference target (null for <see cref="ReferenceMatch.Id"/>).</summary>
    public static MemberDescriptor? MatchMember(EntityDescriptor target, ReferenceMatch mode) => mode switch
    {
        ReferenceMatch.Display => target.Display,
        ReferenceMatch.Key => target.ImportKey,
        _ => null,
    };

    public static string Name(ReferenceMatch mode) => mode switch
    {
        ReferenceMatch.Display => "display",
        ReferenceMatch.Key => "key",
        _ => "id",
    };

    public static ReferenceMatch? ParseMatch(string? text) => text switch
    {
        "display" => ReferenceMatch.Display,
        "key" => ReferenceMatch.Key,
        "id" => ReferenceMatch.Id,
        _ => null,
    };

    private static HashSet<string> AggregatedParts(ModelRegistry registry) => Parts.GetValue(registry, static r =>
    {
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in r.Entities)
            foreach (var c in owner.Collections)
                if (c.IsAggregated) parts.Add(c.ElementEntityId);
        return parts;
    });
}
