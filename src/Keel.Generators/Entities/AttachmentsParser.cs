using System.Globalization;
using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>An [Attachments] declaration: limits (0 = the host's) and the normalized Accept list.</summary>
internal sealed record AttachmentsModel(int MaxCount, long MaxBytes, EquatableArray<string> Accept);

/// <summary>
/// <c>[Attachments]</c> on an entity class. Problems are KEEL044 "Invalid attachments declaration": not a stored entity (telemetry,
/// parameters objects), MaxCount outside 0..1000, negative MaxBytes, Accept entries that are neither <c>type/subtype</c> nor <c>.ext</c>
/// or are script-capable (SVG, HTML).
/// </summary>
internal static class AttachmentsParser
{
    public const int MaxCount = 1000;

    public static AttachmentsModel? Parse(INamedTypeSymbol type, ModelKind kind, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var a = type.FindAttribute(KnownNames.AttachmentsAttribute);
        if (a is null) return null;
        void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAttachments, location, type.Name, reason));
        if (kind != ModelKind.Entity)
        {
            Report("[Attachments] applies to stored entities only (not telemetry or parameters objects)");
            return null;
        }
        var errors = diagnostics.Count;
        var maxCount = a.GetNamedInt("MaxCount", 0);
        if (maxCount is < 0 or > MaxCount) Report($"MaxCount must be between 0 (host default) and {MaxCount}");
        var maxBytes = a.TryGetNamedArgument("MaxBytes", out var mb) && mb.Value is { } v ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0L;
        if (maxBytes < 0) Report("MaxBytes must not be negative");
        var accept = new List<string>();
        foreach (var raw in (a.GetNamedString("Accept") ?? "").Split(';'))
        {
            var entry = raw.Trim().ToLowerInvariant();
            if (entry.Length == 0) continue;
            if (!MemberParser.IsAcceptEntry(entry)) { Report($"Accept entry '{entry}' is not a content type (type/subtype) or an extension (.ext)"); continue; }
            if (entry is "image/svg+xml" or ".svg" or "text/html" or ".html" or ".htm" or ".xhtml" or "application/xhtml+xml")
            {
                Report($"Accept entry '{entry}' is script-capable and not allowed");
                continue;
            }
            if (!accept.Contains(entry)) accept.Add(entry);
        }
        return diagnostics.Count > errors ? null : new AttachmentsModel(maxCount, maxBytes, accept.ToEquatableArray());
    }

    public static void Emit(SourceBuilder w, AttachmentsModel model) =>
        w.Line($"Attachments = new global::Keel.Metadata.AttachmentsDescriptor {{ MaxCount = {Literal(model.MaxCount)}, " +
            $"MaxBytes = {Literal(model.MaxBytes)}, Accept = [{string.Join(", ", model.Accept.Select(s => Literal(s)))}] }},");
}
