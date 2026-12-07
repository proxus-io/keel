using System.Text.Json;
using Keel.Data;
using Sample.Inventory;
using Sample.Telemetry;

namespace Keel.Generators.Tests;

/// <summary>Generated Read/Write: one sink call per member, in order; null handling; enum/JSON/UTC conversions.</summary>
public sealed class AccessorTests
{
    [Fact]
    public void Product_WriteThenRead_RoundTrips()
    {
        using var json = JsonDocument.Parse("""{"color":"red","sizes":[1,2]}""");
        var original = new Product
        {
            Id = Guid.CreateVersion7(),
            Name = "Widget",
            Sku = "W-1",
            Price = 12.5m,
            Cost = 7.25m,
            Stock = 3,
            Status = ProductStatus.Active,
            CategoryId = Guid.NewGuid(),
            OwnerId = Guid.NewGuid(),
            ReleasedOn = new DateOnly(2026, 1, 2),
            Attributes = json.RootElement.Clone(),
            UpdatedAt = new DateTimeOffset(2026, 3, 4, 10, 0, 0, TimeSpan.FromHours(3)),
        };
        var sink = new RecordingSink();
        original.Write(sink);

        Assert.Equal(Enumerable.Range(0, Product.Descriptor.Members.Count), sink.Calls.Select(c => c.Member));
        Assert.Equal("Int32", sink.Calls[6].Method);
        Assert.Equal(1, sink.Calls[6].Value);
        Assert.Equal("Json", sink.Calls[10].Method);
        Assert.Equal(TimeSpan.Zero, ((DateTimeOffset)sink.Calls[11].Value!).Offset);

        var copy = Product.Read(new ArraySource(sink.Calls.Select(c => c.Value).ToArray()));
        Assert.Equal(original.Id, copy.Id);
        Assert.Equal(original.Name, copy.Name);
        Assert.Equal(original.Cost, copy.Cost);
        Assert.Equal(original.Status, copy.Status);
        Assert.Equal(original.CategoryId, copy.CategoryId);
        Assert.Equal(original.ReleasedOn, copy.ReleasedOn);
        Assert.Equal(original.UpdatedAt, copy.UpdatedAt);
        Assert.Equal("red", copy.Attributes!.Value.GetProperty("color").GetString());
    }

    [Fact]
    public void InheritedMembers_WriteThenRead_RoundTrip()
    {
        var original = new Inspection
        {
            Id = Guid.CreateVersion7(),
            CreatedAt = new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.Zero),
            CreatedBy = Guid.NewGuid(),
            Title = "Dock 3",
            Passed = true,
        };
        var sink = new RecordingSink();
        original.Write(sink);
        Assert.Equal(["Guid", "DateTime", "Guid", "Null", "String", "Null", "Boolean", "Null", "Null"], sink.Calls.Select(c => c.Method));

        var copy = Inspection.Read(new ArraySource(sink.Calls.Select(c => c.Value).ToArray()));
        Assert.Equal((original.Id, original.CreatedAt, original.CreatedBy, original.Title, true), (copy.Id, copy.CreatedAt, copy.CreatedBy, copy.Title, copy.Passed));
        Assert.Null(copy.ModifiedAt);
    }

    [Fact]
    public void Nulls_AreWrittenAsWriteNull()
    {
        var sink = new RecordingSink();
        new Product { Name = "x", Sku = "y" }.Write(sink);
        Assert.All(new[] { 7, 9, 10 }, i => Assert.Equal("Null", sink.Calls[i].Method));

        var copy = Product.Read(new ArraySource(sink.Calls.Select(c => c.Value).ToArray()));
        Assert.Null(copy.CategoryId);
        Assert.Null(copy.ReleasedOn);
        Assert.Null(copy.Attributes);
    }

    [Fact]
    public void Telemetry_WritesInDescriptorOrder()
    {
        var sink = new RecordingSink();
        new SensorReading { DeviceId = Guid.NewGuid(), Metric = "temp", Value = 21.5, Quality = 1, Timestamp = DateTimeOffset.UtcNow }
            .Write(sink);
        Assert.Equal(["Guid", "String", "Double", "Int32", "DateTime"], sink.Calls.Select(c => c.Method));
    }

    private sealed class RecordingSink : IValueSink
    {
        public List<(string Method, int Member, object? Value)> Calls { get; } = [];
        public void WriteNull(int member) => Calls.Add(("Null", member, null));
        public void WriteString(int member, string value) => Calls.Add(("String", member, value));
        public void WriteInt32(int member, int value) => Calls.Add(("Int32", member, value));
        public void WriteInt64(int member, long value) => Calls.Add(("Int64", member, value));
        public void WriteDecimal(int member, decimal value) => Calls.Add(("Decimal", member, value));
        public void WriteDouble(int member, double value) => Calls.Add(("Double", member, value));
        public void WriteBoolean(int member, bool value) => Calls.Add(("Boolean", member, value));
        public void WriteGuid(int member, Guid value) => Calls.Add(("Guid", member, value));
        public void WriteDateTime(int member, DateTimeOffset value) => Calls.Add(("DateTime", member, value));
        public void WriteDate(int member, DateOnly value) => Calls.Add(("Date", member, value));
        public void WriteJson(int member, string json) => Calls.Add(("Json", member, json));
    }

    private sealed class ArraySource(object?[] values) : IValueSource
    {
        public bool IsNull(int member) => values[member] is null;
        public string GetString(int member) => (string)values[member]!;
        public int GetInt32(int member) => (int)values[member]!;
        public long GetInt64(int member) => (long)values[member]!;
        public decimal GetDecimal(int member) => (decimal)values[member]!;
        public double GetDouble(int member) => (double)values[member]!;
        public bool GetBoolean(int member) => (bool)values[member]!;
        public Guid GetGuid(int member) => (Guid)values[member]!;
        public DateTimeOffset GetDateTime(int member) => (DateTimeOffset)values[member]!;
        public DateOnly GetDate(int member) => (DateOnly)values[member]!;
        public string GetJson(int member) => (string)values[member]!;
    }
}
