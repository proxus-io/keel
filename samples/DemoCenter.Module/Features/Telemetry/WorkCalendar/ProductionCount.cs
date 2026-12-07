using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:production-count
/// <summary>
/// Good and scrap parts a machine counted in one hour (feature telemetry.work-calendar). The machine is contained in a line whose site
/// has a zone and a work calendar, so the business zone is derived (containment: count → machine → line, the line inherits the site's
/// zone): "this production day" means the 06:00–06:00 day of the machine's own plant, row by row, whoever asks. <see cref="SiteId"/> is
/// bookkeeping for grouping per plant (no relation).
/// </summary>
[Entity(DisplayMember = nameof(CountedAt), NavigationGroup = "Telemetry")]
public sealed partial class ProductionCount
{
    public Guid Id { get; set; }

    [Reference<Machine>(Relation = "countedOn", Inverse = "counts", RelationCaption = "Counted on", InverseCaption = "Counts", Containment = true)]
    public Guid MachineId { get; set; }

    [Reference<Facility>(Relation = "")]
    public Guid SiteId { get; set; }

    public DateTimeOffset CountedAt { get; set; }

    [Range(0, 100_000)]
    public int Good { get; set; }

    [Range(0, 100_000)]
    public int Scrap { get; set; }
}
#endregion

/// <summary>
/// Feature telemetry.work-calendar: the Bursa site gets its zone and calendar, Berlin and Chicago plants (site, area, line, one press
/// each) join it, and every press counts parts hourly for the last 14 days (deterministic). Facility ids fac11170-…-07..12, machines
/// 3ac41e00-…-08/09, counts 9c0d0000-…. The calendars themselves are tenant data (<c>keel.work_calendar</c>), seeded by the host.
/// </summary>
public sealed class ProductionCountSeed : IDemoSeed
{
    public string Feature => "telemetry.work-calendar";
    public int Version => 1;

    public const string ThreeShift = "ThreeShift", TwoShift = "TwoShift";
    public static readonly TimeSpan History = TimeSpan.FromDays(14);

    /// <summary>(press machine n, site facility n) of the three plants.</summary>
    public static readonly (int Machine, int Site)[] Presses = [(1, 1), (8, 7), (9, 10)];

    public static Guid CountId(int n) => DemoSeeds.Id("9c0d0000", n);

    /// <summary>(n, name, code, kind, parent n or 0, zone, calendar).</summary>
    private static readonly (int N, string Name, string Code, FacilityKind Kind, int Parent, string? Zone, string? Calendar)[] Facilities =
    [
        (7, "Berlin Plant", "BER", FacilityKind.Site, 0, "Europe/Berlin", ThreeShift),
        (8, "Berlin Press Shop", "BER-PRS", FacilityKind.Area, 7, null, null),
        (9, "Berlin Line 1", "BER-L1", FacilityKind.Line, 8, null, null),
        (10, "Chicago Plant", "CHI", FacilityKind.Site, 0, "America/Chicago", ThreeShift),
        (11, "Chicago Press Shop", "CHI-PRS", FacilityKind.Area, 10, null, null),
        (12, "Chicago Line 1", "CHI-L1", FacilityKind.Line, 11, null, null),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using (var session = context.System(DemoTenants.Acme, "demo seed work calendar plants"))
        {
            if (await session.GetAsync<Facility>(MachineSeed.FacilityId(1), cancellationToken: cancellationToken) is { } bursa)
            {
                bursa.TimeZone = "Europe/Istanbul";
                bursa.Calendar = TwoShift;
            }
            foreach (var (n, name, code, kind, parent, zone, calendar) in Facilities)
            {
                var f = context.Create<Facility>(session, MachineSeed.FacilityId(n));
                (f.Name, f.Code, f.Kind, f.TimeZone, f.Calendar) = (name, code, kind, zone, calendar);
                f.ParentId = parent == 0 ? null : MachineSeed.FacilityId(parent);
            }
            foreach (var (n, name, code, line) in new[] { (8, "Press B1", "B1", 9), (9, "Press C1", "C1", 12) })
            {
                var m = context.Create<Machine>(session, MachineSeed.MachineId(n));
                (m.Name, m.Code, m.LineId) = (name, code, MachineSeed.FacilityId(line));
            }
            await session.CommitAsync(cancellationToken);
        }
        // The new presses are documented like the others (model.relation-filters counts "machines without a manual").
        await using (var links = context.System(DemoTenants.Acme, "demo seed work calendar press manuals"))
        {
            foreach (var n in new[] { 8, 9 })
                if (await links.GetAsync<Machine>(MachineSeed.MachineId(n), cancellationToken: cancellationToken) is { } press)
                    await links.LinkAsync(press, Machine.Collections.Manuals, [MachineSeed.ManualId(1)], cancellationToken);
            await links.CommitAsync(cancellationToken);
        }
        await using var counts = context.System(DemoTenants.Acme, "demo seed production counts");
        var id = 0;
        foreach (var (machine, site) in Presses)
            foreach (var at in Hours(context.Now))
            {
                var c = context.Create<ProductionCount>(counts, CountId(++id));
                c.MachineId = MachineSeed.MachineId(machine);
                c.SiteId = MachineSeed.FacilityId(site);
                c.CountedAt = at;
                (c.Good, c.Scrap) = Parts(machine, at);
            }
        await counts.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The counted hours: <see cref="History"/> up to and including the hour in progress, so every plant's current production day (it
    /// starts on a full hour) already has a count right after the seed, even in its first hour (Chicago's day starts at 12:00 UTC).
    /// </summary>
    public static IEnumerable<DateTimeOffset> Hours(DateTimeOffset now)
    {
        var current = new DateTimeOffset(now.UtcDateTime.Date.AddHours(now.UtcDateTime.Hour), TimeSpan.Zero);
        for (var at = current - History; at <= current; at = at.AddHours(1)) yield return at;
    }

    /// <summary>Parts of one hour: 40–60 good (machine and hour decide), every 13th hour a few scrap.</summary>
    public static (int Good, int Scrap) Parts(int machine, DateTimeOffset hour)
    {
        var slot = hour.ToUnixTimeSeconds() / 3600;
        return ((int)(40 + (slot * 7 + machine * 11) % 21), slot % 13 == machine % 13 ? 3 : 0);
    }
}
