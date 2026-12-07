using System.Text.Json;

namespace DemoCenter.Tests;

/// <summary>The feature.json catalog read with JsonDocument (no serializer contracts to keep in sync with the web types).</summary>
public sealed record FeatureEntry(string File, string Folder, JsonElement Root)
{
    public string Id => Str("id") ?? "";
    public string Area => Str("area") ?? "";
    public string Status => Str("status") ?? "";
    public bool Shown => Status is "ready" or "preview";
    public string? Str(string name) => Root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public IEnumerable<JsonElement> Array(string name) =>
        Root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    public IEnumerable<string> Strings(string name) => Array(name).Select(e => e.GetString() ?? "");
    public IEnumerable<string> ModelStrings(string name) =>
        Root.TryGetProperty("model", out var m) && m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(e => e.GetString() ?? "") : [];
}

public static class Catalog
{
    public static readonly string Root = FindRoot();
    public static readonly string Module = Path.Combine(Root, "samples", "DemoCenter.Module");

    public static readonly IReadOnlyList<FeatureEntry> Features = Directory
        .EnumerateFiles(Path.Combine(Module, "Features"), "feature.json", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(f => new FeatureEntry(f, Path.GetRelativePath(Path.Combine(Module, "Features"), Path.GetDirectoryName(f)!).Replace('\\', '/'),
            JsonDocument.Parse(File.ReadAllText(f)).RootElement.Clone()))
        .ToList();

    public static readonly JsonElement Areas = Read(Path.Combine(Module, "catalog", "areas.json"));
    public static readonly JsonElement Uncovered = Read(Path.Combine(Module, "catalog", "uncovered.json"));

    public static JsonElement Read(string path) => JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();

    public static string Repo(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Keel.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Keel.slnx not found above " + AppContext.BaseDirectory);
    }
}
