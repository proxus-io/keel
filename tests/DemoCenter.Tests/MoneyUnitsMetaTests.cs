using System.Buffers;
using System.Text.Json;
using DemoCenter.Module;
using Keel.AspNetCore.Meta;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Security;
using Keel.Runtime.Settings;
using Keel.Runtime.Text;

namespace DemoCenter.Tests;

/// <summary>Row currency and unit conversion of <see cref="PriceQuote"/> (ui.formats): descriptor and <c>/api/meta</c>.</summary>
public sealed class MoneyUnitsMetaTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);
    private static readonly SecurityEngine Engine = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);

    private static JsonElement Member(string name)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) MetaWriter.Write(w, Registry, Engine.For([DemoRoles.Administrator]));
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        var entity = doc.RootElement.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == PriceQuote.EntityId);
        return entity.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name).Clone();
    }

    [Fact]
    public void RowCurrency_And_ConvertUnits_ReachMeta()
    {
        var e = Registry.Get(PriceQuote.EntityId);
        var amount = e.Members.Single(m => m.Name == nameof(PriceQuote.Amount));
        Assert.Equal((nameof(PriceQuote.CurrencyCode), "currency"), (amount.CurrencyMember, amount.Format));

        var meta = Member(nameof(PriceQuote.Amount));
        Assert.Equal("currency", meta.GetProperty("format").GetString());
        Assert.Equal("CurrencyCode", meta.GetProperty("currencyMember").GetString());
        Assert.False(meta.TryGetProperty("convertUnits", out _));

        var fee = Member(nameof(PriceQuote.Fee));
        Assert.Equal("currency", fee.GetProperty("format").GetString());
        Assert.False(fee.TryGetProperty("currencyMember", out _));

        var temp = Member(nameof(PriceQuote.StorageTemperature));
        Assert.True(temp.GetProperty("convertUnits").GetBoolean());
        Assert.Equal("Cel", temp.GetProperty("quantity").GetProperty("ucum").GetString());
    }

    [Fact]
    public void CurrencySetting_IsOrganizationScoped_WithIso4217Choices()
    {
        var currency = BuiltInSettings.Create(["en"]).Single(s => s.Key == BuiltInSettings.Currency);
        Assert.Equal(SettingScopes.Tenant, currency.Scopes);
        Assert.Equal(CurrencyCodes.All, currency.Choices);
        Assert.All(CurrencyCodes.All, c => Assert.Matches("^[A-Z]{3}$", c));
        Assert.Equal(CurrencyCodes.All.Count, CurrencyCodes.All.Distinct().Count());
        Assert.True(CurrencyCodes.IsKnown("TRY"));
        Assert.False(CurrencyCodes.IsKnown("try"));
    }
}
