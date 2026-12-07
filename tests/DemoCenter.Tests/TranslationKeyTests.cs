using System.Text.Json;
using Keel.Generated;
using Keel.Metadata;

namespace DemoCenter.Tests;

/// <summary>
/// Every model key of the Demo Center translations names something the model has. A key the model does not know is silently ignored at
/// runtime (the caption stays English), e.g. <c>enum:Demo.ProductStatus.Active</c> instead of <c>enum:Demo.Product.Status.Active</c>
/// (enum captions are keyed by member, not by enum type) — which also broke importing Turkish enum captions.
/// </summary>
public sealed class TranslationKeyTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);

    private static HashSet<string> ModelKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in Registry.Entities)
        {
            keys.Add("entity:" + e.Id);
            foreach (var m in e.Members)
            {
                keys.Add("member:" + m.Id);
                foreach (var v in m.EnumValues) keys.Add("enum:" + m.Id + "." + v.Name);
            }
        }
        foreach (var r in Registry.Relations)
        {
            keys.Add("relation:" + r.Id);
            keys.Add("relation:" + r.Id + ".inverse");
        }
        return keys;
    }

    [Fact]
    public void Entity_member_and_enum_keys_exist_in_the_model()
    {
        var known = ModelKeys();
        foreach (var file in Directory.GetFiles(Path.Combine(Catalog.Module, "i18n"), "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var unknown = doc.RootElement.GetProperty("messages").EnumerateObject().Select(p => p.Name)
                .Where(k => k.StartsWith("entity:", StringComparison.Ordinal) || k.StartsWith("member:", StringComparison.Ordinal)
                    || k.StartsWith("enum:", StringComparison.Ordinal) || k.StartsWith("relation:", StringComparison.Ordinal))
                .Where(k => !known.Contains(k)).ToList();
            Assert.True(unknown.Count == 0, $"{Path.GetFileName(file)}: unknown keys {string.Join(", ", unknown)}");
        }
    }
}
