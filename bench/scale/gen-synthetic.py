#!/usr/bin/env python3
"""Generates a synthetic Keel solution for generator/build scale measurements (bench/scale/run-scale.sh).

  python3 bench/scale/gen-synthetic.py <out-dir> [--entities 300] [--seed 42]

<out-dir>/Synthetic.Model   one module ([assembly: KeelModule("Synthetic")]) with N entities of 10-15 members each:
                            strings, numbers, an enum, dates, booleans, JSON, and 1-2 [Reference<>] members to earlier
                            entities (some required), plus a [KeelRoles] class (Administrator, Reader, Clerk with object
                            and member rules on 60 entities).
<out-dir>/Synthetic.Host    a Native AOT web host ([assembly: KeelHost]) that references the module, Keel.AspNetCore and
                            Keel.Tooling exactly like samples/Sample.Host (minus the seed), and runs `keel ...` commands.
Directory.Build.props/.targets and Directory.Packages.props import the repository's, so the projects build with the same
analyzers (TreatWarningsAsErrors, AOT/trim analyzers), package versions and patched runtime packs as the repository.
Deterministic for a given seed. The output is not part of the repository.
"""
import argparse
import os
import random

parser = argparse.ArgumentParser()
parser.add_argument("out")
parser.add_argument("--entities", type=int, default=300)
parser.add_argument("--seed", type=int, default=42)
args = parser.parse_args()

repo = os.path.realpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
out = os.path.realpath(args.out)
model_dir = os.path.join(out, "Synthetic.Model")
host_dir = os.path.join(out, "Synthetic.Host")
os.makedirs(os.path.join(model_dir, "Entities"), exist_ok=True)
os.makedirs(host_dir, exist_ok=True)


def write(path, text):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


def name(i):
    return f"Entity{i:03d}"


write(os.path.join(out, "Directory.Build.props"),
      f'<Project>\n  <Import Project="{repo}/Directory.Build.props" />\n</Project>\n')
write(os.path.join(out, "Directory.Build.targets"),
      f'<Project>\n  <Import Project="{repo}/Directory.Build.targets" />\n</Project>\n')
write(os.path.join(out, "Directory.Packages.props"),
      f'<Project>\n  <Import Project="{repo}/Directory.Packages.props" />\n</Project>\n')
write(os.path.join(out, "global.json"), open(os.path.join(repo, "global.json"), encoding="utf-8").read())
write(os.path.join(out, "Synthetic.slnx"),
      '<Solution>\n  <Project Path="Synthetic.Model/Synthetic.Model.csproj" />\n'
      '  <Project Path="Synthetic.Host/Synthetic.Host.csproj" />\n</Solution>\n')

write(os.path.join(model_dir, "Synthetic.Model.csproj"), f"""<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="{repo}/src/Keel.Generators/build/Keel.Generators.props" />
  <PropertyGroup>
    <RootNamespace>Synthetic.Model</RootNamespace>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
</Project>
""")
write(os.path.join(model_dir, "Module.cs"), '[assembly: Keel.KeelModule("Synthetic")]\n')
write(os.path.join(model_dir, "Enums.cs"), """using Keel;

namespace Synthetic.Model;

public enum SyntheticStatus
{
    [Caption("New")] New = 0,
    [Caption("Open")] Open = 1,
    [Caption("Closed")] Closed = 2,
    [Caption("Archived")] Archived = 3,
}
""")

rng = random.Random(args.seed)
# Optional member pool: (declaration, needs DataAnnotations)
pool = [
    "[StringLength(40)] public string? Code {{ get; set; }}",
    "public string? Notes {{ get; set; }}",
    "public decimal Amount {{ get; set; }}",
    "[Range(0, 100000)] public decimal? Discount {{ get; set; }}",
    "public int Quantity {{ get; set; }}",
    "public long Counter {{ get; set; }}",
    "public double Ratio {{ get; set; }}",
    "public bool Active {{ get; set; }}",
    "public SyntheticStatus Status {{ get; set; }}",
    "public DateTimeOffset CreatedAt {{ get; set; }}",
    "public DateOnly? DueOn {{ get; set; }}",
    "public Guid OwnerId {{ get; set; }}",
    "public Guid? ExternalId {{ get; set; }}",
    "[Member(Filterable = false, Sortable = false, Groupable = false)] public JsonElement? Attributes {{ get; set; }}",
    "[Member(ReadOnly = true)] public DateTimeOffset UpdatedAt {{ get; set; }}",
    "[StringLength(254)] public string Email {{ get; set; }} = \"\";",
    "[Member(Hidden = true)] public int Revision {{ get; set; }}",
]
owner_entities = []
for i in range(1, args.entities + 1):
    total = rng.randint(10, 15)                      # members including Id and Name
    refs = [] if i == 1 else rng.sample(range(1, i), k=min(i - 1, rng.choice([1, 1, 2])))
    optional = total - 2 - len(refs)
    members = rng.sample(pool, k=optional)
    if any("OwnerId" in m for m in members):
        owner_entities.append(i)
    lines = ["    public Guid Id { get; set; }", "", "    [StringLength(200)] public string Name { get; set; } = \"\";"]
    for m in members:
        lines.append("    " + m.format())
    for r in refs:
        nullable = "?" if rng.random() < 0.6 else ""
        lines.append(f"    [Reference<{name(r)}>] public Guid{nullable} {name(r)}Id {{ get; set; }}")
    group = f"Area{(i - 1) // 25 + 1:02d}"
    write(os.path.join(model_dir, "Entities", f"{name(i)}.cs"), f"""using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Keel;

namespace Synthetic.Model;

/// <summary>Synthetic entity {i} of {args.entities}.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "{group}")]
public sealed partial class {name(i)}
{{
{os.linesep.join(lines)}
}}
""".replace(os.linesep, "\n"))

clerk = []
for i in rng.sample(range(1, args.entities + 1), k=min(60, args.entities)):
    clerk.append(f"            .Allow({name(i)}.EntityId, Read | Navigate)")
for i in owner_entities[:20]:
    clerk.append(f"            .AllowObjects({name(i)}.EntityId, Crit.IsCurrentUser({name(i)}.Fields.OwnerId), Read | Write)")
write(os.path.join(model_dir, "Roles.cs"), """using Keel;
using Keel.Criteria;
using Keel.Security;
using static Keel.Security.Operations;

namespace Synthetic.Model;

public static class SyntheticRoles
{
    [KeelRoles]
    public static IEnumerable<RoleDefinition> Roles() =>
    [
        RoleDefinition.Create("Administrator").Administrative().Build(),
        RoleDefinition.Create("Reader", PermissionPolicy.ReadOnlyAllByDefault).Build(),
        RoleDefinition.Create("Clerk", PermissionPolicy.DenyAllByDefault)
""" + "\n".join(clerk) + """
            .Build(),
    ];
}
""")

write(os.path.join(host_dir, "Synthetic.Host.csproj"), f"""<Project Sdk="Microsoft.NET.Sdk.Web">
  <Import Project="{repo}/src/Keel.Generators/build/Keel.Generators.props" />
  <PropertyGroup>
    <RootNamespace>Synthetic.Host</RootNamespace>
    <IsPackable>false</IsPackable>
    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
    <EnableRequestDelegateGenerator>false</EnableRequestDelegateGenerator>
    <UseSystemResourceKeys>true</UseSystemResourceKeys>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{repo}/src/Keel.AspNetCore/Keel.AspNetCore.csproj" />
    <ProjectReference Include="{repo}/src/Keel.Tooling/Keel.Tooling.csproj" />
    <ProjectReference Include="../Synthetic.Model/Synthetic.Model.csproj" />
  </ItemGroup>
</Project>
""")
write(os.path.join(host_dir, "Program.cs"), """using Keel.AspNetCore;
using Keel.Generated;
using Keel.Metadata;
using Keel.Tooling;

[assembly: Keel.KeelHost]

// `keel ...` commands (emit, migrate, ch apply, bootstrap-roles) run instead of the web host.
if (args is ["keel", ..])
{
    var settings = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
    return await KeelCommands.RunAsync(args, new ModelRegistry(KeelModules.All), new KeelSettings(key => settings.Configuration[key]));
}
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddKeel(options => options.Modules = KeelModules.All);
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapKeelHealth();
app.MapKeel();
await app.RunAsync();
return 0;
""")
print(f"{args.entities} entities -> {out} (entities with OwnerId: {len(owner_entities)})")
