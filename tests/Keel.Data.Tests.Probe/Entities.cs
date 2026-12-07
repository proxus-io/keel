using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Keel;

namespace Keel.Data.Tests.Probe;

public enum Shade
{
    [Caption("Bright red")] Red = 1,
    Green = 2,
    [Caption("Deep blue")] Blue = 7,
}

[Entity(DisplayMember = nameof(Name))]
public sealed partial class Bucket
{
    public Guid Id { get; set; }

    [StringLength(50)]
    public string Name { get; set; } = "";

    public Guid OwnerId { get; set; }
}

/// <summary>Every supported member type, non-nullable and nullable (PostgreSQL).</summary>
[Entity(DisplayMember = nameof(Name))]
public sealed partial class AllTypes
{
    public Guid Id { get; set; }
    [StringLength(100)] public string Name { get; set; } = "";
    public string? Note { get; set; }
    public int Count { get; set; }
    public int? MaybeCount { get; set; }
    public long Big { get; set; }
    public long? MaybeBig { get; set; }
    public decimal Amount { get; set; }
    public decimal? MaybeAmount { get; set; }
    public double Ratio { get; set; }
    public double? MaybeRatio { get; set; }
    public bool Flag { get; set; }
    public bool? MaybeFlag { get; set; }
    public Guid Token { get; set; }
    public Guid? MaybeToken { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset? MaybeAt { get; set; }
    public DateTime Utc { get; set; }
    public DateOnly Day { get; set; }
    public DateOnly? MaybeDay { get; set; }
    public Shade Shade { get; set; }
    public Shade? MaybeShade { get; set; }
    public JsonElement Data { get; set; }
    public JsonElement? MaybeData { get; set; }
    [Reference<Bucket>] public Guid? BucketId { get; set; }
    [RenamedFrom("LegacyCode")] [StringLength(20)] public string? Code { get; set; }
}

/// <summary>Every supported member type in ClickHouse (RowBinary round trip).</summary>
[Telemetry(nameof(At), OrderBy = [nameof(Source), nameof(Kind)], TtlDays = 30)]
public sealed partial class Signal
{
    public Guid Source { get; set; }
    [Member(LowCardinality = true)] public string Kind { get; set; } = "";
    public string? Label { get; set; }
    public int Count { get; set; }
    public int? MaybeCount { get; set; }
    public long Big { get; set; }
    public long? MaybeBig { get; set; }
    public decimal Amount { get; set; }
    public decimal? MaybeAmount { get; set; }
    public double Value { get; set; }
    public double? MaybeValue { get; set; }
    public bool Flag { get; set; }
    public bool? MaybeFlag { get; set; }
    public Guid Token { get; set; }
    public Guid? MaybeToken { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset? MaybeAt { get; set; }
    public DateOnly Day { get; set; }
    public DateOnly? MaybeDay { get; set; }
    public Shade Shade { get; set; }
    public Shade? MaybeShade { get; set; }
    public JsonElement? Data { get; set; }
}

/// <summary>Dependent lookup probe: <see cref="Depot.TownId"/> may only reference an active town of the depot's region.</summary>
[Entity(DisplayMember = nameof(Name))]
public sealed partial class Region
{
    public Guid Id { get; set; }
    [StringLength(50)] public string Name { get; set; } = "";
}

[Entity(DisplayMember = nameof(Name))]
public sealed partial class Town
{
    public Guid Id { get; set; }
    [StringLength(50)] public string Name { get; set; } = "";
    [Reference<Region>] public Guid RegionId { get; set; }
    public bool Active { get; set; } = true;
}

[Entity(DisplayMember = nameof(Name))]
public sealed partial class Depot
{
    public Guid Id { get; set; }
    [StringLength(50)] public string Name { get; set; } = "";
    [Reference<Region>] public Guid? RegionId { get; set; }
    [Reference<Town>(DataSourceCriteria = """{"and":[{"field":"RegionId","op":"eq","var":"this.RegionId"},{"field":"Active","op":"eq","value":true}]}""")]
    public Guid? TownId { get; set; }
}
