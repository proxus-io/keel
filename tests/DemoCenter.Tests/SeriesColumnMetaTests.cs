using System.Buffers;
using System.Text.Json;
using DemoCenter.Module;
using Keel.AspNetCore.Meta;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Security;
using Keel.Runtime.Views;
using Keel.Security;
using Keel.Views;

namespace DemoCenter.Tests;

/// <summary>
/// Latest-value list columns of time-series properties (telemetry.series, <c>MachineViews</c>): a bound series is a list column, the
/// default list offers the others hidden, meta trims them like the series (LineGuest has Power denied), lookup views never carry them,
/// rollups are no columns and a series column has no footer total.
/// </summary>
public sealed class SeriesColumnMetaTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);
    private static readonly SecurityEngine Engine = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);

    private static JsonElement Entity(string id, params string[] roles)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) MetaWriter.Write(w, Registry, Engine.For(roles));
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id).Clone();
    }

    private static List<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? [.. v.EnumerateArray().Select(x => x.GetString()!)] : [];

    [Fact]
    public void MachineList_ShowsDeclaredSeriesColumns_AndOffersTheOthersHidden()
    {
        var list = Entity(Machine.EntityId, DemoRoles.Administrator).GetProperty("listView");
        var columns = Strings(list, "columns");
        Assert.Equal(["Name", "Code", "Line.Name", "Temperature", "Power"], columns.Take(5));
        Assert.Contains("Vibration", columns);
        Assert.Equal(["Vibration"], Strings(list, "hiddenColumns").Where(c => c is "Temperature" or "Power" or "Vibration"));
        Assert.Equal(130, list.GetProperty("widths").GetProperty("Temperature").GetInt32());
        // Lookup views never carry series columns.
        Assert.DoesNotContain("Temperature", Strings(Entity(Machine.EntityId, DemoRoles.Administrator).GetProperty("lookupView"), "columns"));
    }

    [Fact]
    public void DeniedSeries_IsNoColumn_ForThePersona()
    {
        var guest = Entity(Machine.EntityId, DemoRoles.LineGuest);
        var columns = Strings(guest.GetProperty("listView"), "columns");
        Assert.Contains("Temperature", columns);
        Assert.DoesNotContain("Power", columns);
        Assert.DoesNotContain("Power", Strings(guest.GetProperty("listView"), "hiddenColumns"));
    }

    [Fact]
    public void Validation_AcceptsBoundSeries_RejectsRollupsAndTotals()
    {
        var machine = Registry.Get(Machine.EntityId);
        var facility = Registry.Get(Facility.EntityId);
        Assert.True(ViewRules.IsSeriesColumn(machine, "Temperature"));
        Assert.Null(ViewRules.ReferenceError(machine, new LayoutNode { Id = "Temperature", Type = LayoutNodeType.Column }));
        Assert.False(ViewRules.IsSeriesColumn(facility, "AvgTemperature")); // a rollup has no latest value
        Assert.Equal(ViewRules.UnknownItem("AvgTemperature"),
            ViewRules.ReferenceError(facility, new LayoutNode { Id = "AvgTemperature", Type = LayoutNodeType.Column }));
        Assert.NotNull(ViewRules.ReferenceError(machine,
            new LayoutNode { Id = "Power", Type = LayoutNodeType.Column, Summary = Keel.Query.AggregateFunction.Count }));
        // The default list (and Rest()) appends the bound series hidden, never the rollups.
        var defaults = DefaultViewBuilder.ListColumns(facility, new HashSet<string>(StringComparer.Ordinal));
        Assert.DoesNotContain(defaults, n => n.Id == "AvgTemperature");
        var machineDefaults = DefaultViewBuilder.ListColumns(machine, new HashSet<string>(StringComparer.Ordinal) { "Power" });
        Assert.Equal(["Temperature", "Vibration"], machineDefaults.Where(n => !n.Visible).Select(n => n.Id));
    }
}
