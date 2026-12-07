using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Keel.Generators.Common;

/// <summary>Equatable, symbol-free location (safe to keep in pipeline models).</summary>
internal sealed record LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    public Location ToLocation() => Location.Create(FilePath, Span, LineSpan);

    public static LocationInfo? From(Location? location) =>
        location?.SourceTree is null ? null : new(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);

    public static LocationInfo? From(SyntaxNode? node) => node is null ? null : From(node.GetLocation());

    public static LocationInfo? From(ISymbol symbol) => symbol.Locations.Length > 0 ? From(symbol.Locations[0]) : null;

    public static LocationInfo? From(AttributeData attribute) => From(attribute.ApplicationSyntaxReference?.GetSyntax());
}

/// <summary>Equatable diagnostic payload; materialized into a <see cref="Diagnostic"/> only at report time.</summary>
internal sealed record DiagnosticInfo(string Id, LocationInfo? Location, EquatableArray<string> Args)
{
    public static DiagnosticInfo Create(DiagnosticDescriptor descriptor, LocationInfo? location, params string[] args) =>
        new(descriptor.Id, location, new EquatableArray<string>(args));

    public Diagnostic ToDiagnostic() =>
        Diagnostic.Create(
            KeelDiagnostics.Get(Id),
            Location?.ToLocation() ?? Microsoft.CodeAnalysis.Location.None,
            Args.Cast<object?>().ToArray());
}
