using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

/// <summary>Level of a <see cref="Facility"/>.</summary>
public enum FacilityKind
{
    Site,
    Area,
    Line,
}

#region demo:facility
/// <summary>
/// A tree whose parent relation has its own names: <c>partOf</c> / <c>hasPart</c> instead of the default <c>parent</c> / <c>children</c>.
/// A [Hierarchy] parent is always transitive and containment; the graph walks it hop by hop, so a hidden node also cuts off its subtree.
/// <c>RelationSemantic</c> / <c>InverseSemantic</c> give both ends schema.org IRIs (Turtle: <c>owl:ObjectProperty</c> + <c>owl:inverseOf</c>).
/// </summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
[Hierarchy(nameof(ParentId), MaxDepth = 3)]
public sealed partial class Facility
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [Required, StringLength(30)]
    public string Code { get; set; } = "";

    public FacilityKind Kind { get; set; }

    [Reference<Facility>(Relation = "partOf", Inverse = "hasPart", RelationCaption = "Part of", InverseCaption = "Parts",
        RelationSemantic = "schema:containedInPlace", InverseSemantic = "schema:containsPlace")]
    public Guid? ParentId { get; set; }

    /// <summary>Feature telemetry.work-calendar: the site's zone (IANA); areas and lines inherit it from the nearest ancestor that has one.</summary>
    [TimeZone, StringLength(64)]
    public string? TimeZone { get; set; }

    /// <summary>Feature telemetry.work-calendar: the site's work calendar (shifts, production day, holidays); inherited like the zone.</summary>
    [WorkCalendar, StringLength(64)]
    public string? Calendar { get; set; }
}
#endregion
