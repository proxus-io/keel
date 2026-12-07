using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using DemoCenter.Module;
using Keel.Generated;
using Keel.Metadata;

namespace DemoCenter.Tests;

/// <summary>
/// The demo catalog (samples/DemoCenter.Module/Features/**/feature.json) stays consistent with the model, the repository and the
/// framework surface. Rules follow the design: ids and folders, statuses, model references, seeded ids, code regions, docs anchors,
/// related ids, orphans and surface coverage (catalog/uncovered.json lists the deliberate gaps, each with a reason).
/// </summary>
public sealed partial class CatalogTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);
    private static readonly HashSet<string> Ids = Catalog.Features.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"^[a-z]+\.[a-z0-9-]+$")]
    private static partial Regex IdPattern();

    private static void AssertEmpty(IEnumerable<string> problems, string what)
    {
        var list = problems.ToList();
        Assert.True(list.Count == 0, $"{what}:\n  " + string.Join("\n  ", list));
    }

    [Fact]
    public void Catalog_is_not_empty() => Assert.True(Catalog.Features.Count >= 14, $"{Catalog.Features.Count} features");

    [Fact]
    public void Rule1_ids_are_unique_well_formed_and_match_area_and_folder()
    {
        var areas = Catalog.Areas.EnumerateArray().Select(a => a.GetProperty("id").GetString()!).ToHashSet();
        var problems = new List<string>();
        foreach (var f in Catalog.Features)
        {
            if (!IdPattern().IsMatch(f.Id)) problems.Add($"{f.Folder}: id '{f.Id}' is not <area>.<name>");
            if (!f.Id.StartsWith(f.Area + ".", StringComparison.Ordinal)) problems.Add($"{f.Id}: area prefix differs from '{f.Area}'");
            if (!areas.Contains(f.Area)) problems.Add($"{f.Id}: unknown area '{f.Area}'");
            if (!string.Equals(f.Folder.Split('/')[0], f.Area, StringComparison.OrdinalIgnoreCase)) problems.Add($"{f.Id}: folder {f.Folder} is not under area {f.Area}");
        }
        problems.AddRange(Catalog.Features.GroupBy(f => f.Id).Where(g => g.Count() > 1).Select(g => $"duplicate id {g.Key}"));
        AssertEmpty(problems, "Ids");
    }

    [Fact]
    public void Rule2_statuses_dates_and_ready_content()
    {
        var problems = new List<string>();
        foreach (var f in Catalog.Features)
        {
            if (f.Status is not ("ready" or "preview" or "planned")) problems.Add($"{f.Id}: status '{f.Status}'");
            if (f.Str("priority") is not ("P1" or "P2")) problems.Add($"{f.Id}: priority");
            foreach (var key in new[] { "since", "updated" })
                if (f.Str(key) is { } d && !DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    problems.Add($"{f.Id}: {key} '{d}' is not yyyy-MM-dd");
            if (f.Str("since") is null) problems.Add($"{f.Id}: since missing");
            if (string.IsNullOrWhiteSpace(f.Str("title")) || string.IsNullOrWhiteSpace(f.Str("summary"))) problems.Add($"{f.Id}: title/summary");
            if (!f.Strings("personas").Any()) problems.Add($"{f.Id}: no personas");
            if (f.Status != "ready") continue;
            if (!f.Array("demos").Any()) problems.Add($"{f.Id}: ready without demos");
            if (!f.Array("code").Any()) problems.Add($"{f.Id}: ready without code");
            if (!f.Strings("tryThis").Any(s => s.Length > 0)) problems.Add($"{f.Id}: ready without tryThis");
        }
        AssertEmpty(problems, "Statuses and content");
    }

    [Fact]
    public void Rule3_model_references_resolve()
    {
        var roles = Registry.Modules.SelectMany(m => m.Roles).Select(r => r.Name).ToHashSet();
        var collections = Registry.Entities.SelectMany(e => e.Collections).Select(c => c.Id).ToHashSet();
        var machines = Registry.StateMachines.Select(m => m.Id).ToHashSet();
        var personas = DemoPersonas.All.Select(p => p.Id).ToHashSet();
        var problems = new List<string>();
        foreach (var f in Catalog.Features)
        {
            problems.AddRange(f.ModelStrings("entities").Where(e => Registry.Find(e) is null).Select(e => $"{f.Id}: entity {e}"));
            problems.AddRange(f.ModelStrings("actions").Where(a => Registry.FindAction(a) is null).Select(a => $"{f.Id}: action {a}"));
            problems.AddRange(f.ModelStrings("collections").Where(c => !collections.Contains(c)).Select(c => $"{f.Id}: collection {c}"));
            problems.AddRange(f.ModelStrings("stateMachines").Where(m => !machines.Contains(m)).Select(m => $"{f.Id}: state machine {m}"));
            problems.AddRange(f.ModelStrings("roles").Where(r => !roles.Contains(r)).Select(r => $"{f.Id}: role {r}"));
            problems.AddRange(f.ModelStrings("views").Where(v => !ViewExists(v)).Select(v => $"{f.Id}: view {v}"));
            problems.AddRange(f.Strings("personas").Concat(f.Strings("compare")).Where(p => !personas.Contains(p)).Select(p => $"{f.Id}: persona {p}"));
            foreach (var d in f.Array("demos"))
            {
                var kind = d.GetProperty("kind").GetString();
                if (kind is "list" or "detail" or "create")
                {
                    var entity = d.TryGetProperty("entity", out var e) ? e.GetString() : null;
                    if (entity is null || Registry.Find(entity) is null) problems.Add($"{f.Id}: demo entity {entity}");
                    if (kind == "detail" && !d.TryGetProperty("id", out _)) problems.Add($"{f.Id}: detail demo without id");
                }
                if (d.TryGetProperty("view", out var view) && !ViewExists(view.GetString()!)) problems.Add($"{f.Id}: demo view {view}");
            }
        }
        AssertEmpty(problems, "Model references");
    }

    /// <summary>{Module}.{Entity}[.{Name}].{ListView|DetailView|LookupView}: the entity exists and named views are declared in C#.</summary>
    private static bool ViewExists(string viewId)
    {
        var parts = viewId.Split('.');
        if (parts.Length < 3 || parts[^1] is not ("ListView" or "DetailView" or "LookupView")) return false;
        var entityId = parts[0] + "." + parts[1];
        if (Registry.Find(entityId) is null) return false;
        if (parts.Length == 3) return true;
        var name = string.Join('.', parts[2..^1]);
        return Registry.Modules.SelectMany(m => m.Views).Where(v => v.EntityId == entityId).Any(v =>
        {
            var builder = new Keel.Views.ViewsBuilder();
            v.Configure(builder);
            return builder.Specs.Any(s => s.Name == name);
        });
    }

    [Fact]
    public void Rule4_demo_ids_are_seeded()
    {
        var seeds = string.Join('\n', Directory.EnumerateFiles(Catalog.Module, "*Seed.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        var problems = new List<string>();
        foreach (var f in Catalog.Features)
            foreach (var d in f.Array("demos"))
                if (d.TryGetProperty("id", out var id))
                {
                    var text = id.GetString()!;
                    // Seeds build ids as DemoSeeds.Id("<prefix>", n) = "<prefix>-0000-4000-8000-<n:D12>".
                    var m = Regex.Match(text, @"^([0-9a-f]{8})-0000-4000-8000-(\d{12})$");
                    if (!m.Success || !(seeds.Contains($"\"{m.Groups[1].Value}\"", StringComparison.Ordinal) || seeds.Contains(text, StringComparison.Ordinal)))
                        problems.Add($"{f.Id}: demo id {text} is not produced by a *Seed.cs file");
                }
        AssertEmpty(problems, "Seeded ids");
    }

    [Fact]
    public void Rule5_code_paths_and_regions_exist()
    {
        var problems = new List<string>();
        foreach (var f in Catalog.Features)
            foreach (var c in f.Array("code"))
            {
                var path = c.GetProperty("path").GetString()!;
                if (path.StartsWith("samples/Sample.", StringComparison.Ordinal)) problems.Add($"{f.Id}: {path} couples the demo center to Sample.*");
                var full = Catalog.Repo(path);
                if (!File.Exists(full))
                {
                    problems.Add($"{f.Id}: missing {path}");
                    continue;
                }
                var text = File.ReadAllText(full);
                if (!Regions.Balanced(text)) problems.Add($"{f.Id}: unbalanced regions in {path}");
                if (c.TryGetProperty("region", out var r) && !Regions.Names(text).Contains(r.GetString()!))
                    problems.Add($"{f.Id}: region {r} not in {path}");
            }
        foreach (var f in Catalog.Features)
            problems.AddRange(f.Strings("tests").Where(t => !File.Exists(Catalog.Repo(t))).Select(t => $"{f.Id}: missing test {t}"));
        AssertEmpty(problems, "Code paths and regions");
    }

    [Fact]
    public void Rule6_docs_anchors_exist()
    {
        var slugs = FrameworkSurface.ReadmeSlugs().ToHashSet();
        AssertEmpty(Catalog.Features.SelectMany(f => f.Strings("docs").Where(d =>
                !d.StartsWith("README.md#", StringComparison.Ordinal) || !slugs.Contains(d["README.md#".Length..]))
            .Select(d => $"{f.Id}: {d}")), "Docs anchors");
    }

    [Fact]
    public void Rule7_related_ids_exist() =>
        AssertEmpty(Catalog.Features.SelectMany(f => f.Strings("related").Where(r => !Ids.Contains(r)).Select(r => $"{f.Id}: related {r}")), "Related ids");

    [Fact]
    public void Rule8_no_orphan_entities_ui_files_or_seeds()
    {
        var infra = Catalog.Uncovered.GetProperty("infraEntities").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        var referenced = Catalog.Features.SelectMany(f => f.ModelStrings("entities")
            .Concat(f.Array("demos").Where(d => d.TryGetProperty("entity", out _)).Select(d => d.GetProperty("entity").GetString()!))).ToHashSet();
        var problems = Registry.Entities.Where(e => e.Id.StartsWith("Demo.", StringComparison.Ordinal) && !infra.Contains(e.Id) && !referenced.Contains(e.Id)
                && !Registry.Entities.Where(o => referenced.Contains(o.Id)).SelectMany(o => o.Collections).Any(c => c.ElementEntityId == e.Id))
            .Select(e => $"entity {e.Id} is not used by any feature").ToList();
        var codePaths = Catalog.Features.SelectMany(f => f.Array("code")).Select(c => c.GetProperty("path").GetString()!).ToHashSet();
        foreach (var dir in new[] { "overrides", "editors", "slots" })
        {
            var full = Catalog.Repo($"web/apps/demo-center/src/{dir}");
            if (!Directory.Exists(full)) continue;
            problems.AddRange(Directory.EnumerateFiles(full, "*.tsx", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(Catalog.Root, p).Replace('\\', '/'))
                .Where(p => !codePaths.Contains(p)).Select(p => $"{p} is not shown by any feature"));
        }
        var registered = DemoSeeds.All.Select(s => s.GetType()).ToHashSet();
        foreach (var t in typeof(IDemoSeed).Assembly.GetTypes().Where(t => typeof(IDemoSeed).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false }))
            if (!registered.Contains(t)) problems.Add($"seed {t.Name} is not in DemoSeeds.All");
        problems.AddRange(DemoSeeds.All.Where(s => !Ids.Contains(s.Feature)).Select(s => $"seed {s.GetType().Name}: unknown feature {s.Feature}"));
        problems.AddRange(DemoSeeds.All.GroupBy(s => s.Feature).Where(g => g.Count() > 1).Select(g => $"two seeds for {g.Key}"));
        AssertEmpty(problems, "Orphans");
    }

    [Fact]
    public void Rule9_every_surface_item_is_covered_or_listed_as_uncovered()
    {
        var surface = FrameworkSurface.Items();
        var covered = Catalog.Features.Where(f => f.Shown).SelectMany(f => f.Strings("covers")).ToHashSet(StringComparer.Ordinal);
        var items = Catalog.Uncovered.GetProperty("items");
        var listed = items.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
        var missing = surface.Where(s => !covered.Contains(s) && !listed.ContainsKey(s)).ToList();
        Assert.True(missing.Count == 0,
            "Surface items without a demo: cover them in a ready/preview feature or add them to catalog/uncovered.json with a reason:\n"
            + string.Join(",\n", missing.Select(m => $"    \"{m}\": \"TODO\"")));
        var problems = listed.Where(p => string.IsNullOrWhiteSpace(p.Value) || p.Value == "TODO").Select(p => $"{p.Key}: no reason").ToList();
        problems.AddRange(listed.Keys.Where(k => covered.Contains(k)).Select(k => $"{k}: listed as uncovered but covered (remove it)"));
        problems.AddRange(listed.Keys.Where(k => !surface.Contains(k)).Select(k => $"{k}: not part of the surface any more (remove it)"));
        problems.AddRange(covered.Where(c => !surface.Contains(c)).Select(c => $"covers '{c}' is not a surface item"));
        AssertEmpty(problems, "uncovered.json");
    }

    [Fact]
    public void Areas_have_unique_ids_and_every_area_has_a_feature()
    {
        var areas = Catalog.Areas.EnumerateArray().Select(a => a.GetProperty("id").GetString()!).ToList();
        Assert.Equal(areas.Count, areas.Distinct().Count());
        AssertEmpty(areas.Where(a => Catalog.Features.All(f => f.Area != a)).Select(a => $"area {a} has no feature"), "Areas");
    }

    [Fact]
    public void Personas_are_unique_and_use_declared_roles()
    {
        var roles = Registry.Modules.SelectMany(m => m.Roles).Select(r => r.Name).ToHashSet();
        Assert.Equal(DemoPersonas.All.Count, DemoPersonas.All.Select(p => p.Id).Distinct().Count());
        Assert.Equal(DemoPersonas.All.Count, DemoPersonas.All.Select(p => p.UserId).Distinct().Count());
        AssertEmpty(DemoPersonas.All.SelectMany(p => p.Roles.Where(r => !roles.Contains(r)).Select(r => $"{p.Id}: role {r}")), "Persona roles");
    }

    [Fact]
    public void Feature_files_validate_against_required_schema_keys()
    {
        var schema = Catalog.Read(Path.Combine(Catalog.Module, "catalog", "feature.schema.json"));
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToList();
        var allowed = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();
        var problems = new List<string>();
        foreach (var f in Catalog.Features)
        {
            problems.AddRange(required.Where(r => !f.Root.TryGetProperty(r, out _)).Select(r => $"{f.Id}: missing {r}"));
            problems.AddRange(f.Root.EnumerateObject().Where(p => !allowed.Contains(p.Name)).Select(p => $"{f.Id}: unknown key {p.Name}"));
        }
        AssertEmpty(problems, "Schema");
    }

    [Fact]
    public void Reflection_free_host_sources()
    {
        // The AOT host and the module never use System.Reflection (tests may).
        var offenders = new[] { "samples/DemoCenter.Host", "samples/DemoCenter.Module" }
            .SelectMany(d => Directory.EnumerateFiles(Catalog.Repo(d), "*.cs", SearchOption.AllDirectories))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(p => Regex.IsMatch(File.ReadAllText(p), @"System\.Reflection|GetType\(\)\.Get|Activator\."))
            .ToList();
        Assert.Empty(offenders);
    }
}
