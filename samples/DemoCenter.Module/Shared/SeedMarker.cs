using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

/// <summary>Infrastructure (no navigation entry): one row per seeded feature and version, so <c>keel demo seed</c> is re-runnable.</summary>
[Entity(DisplayMember = nameof(Feature), NavigationGroup = null)]
public sealed partial class SeedMarker
{
    public Guid Id { get; set; }

    [StringLength(80)]
    [Unique]
    public string Feature { get; set; } = "";

    public int Version { get; set; }
}
