using Keel.Generators.Common;

namespace Keel.Generators.Hosting;

/// <summary>A module manifest visible to the host (referenced assembly or the host itself).</summary>
internal sealed record ModuleRef(string Name, string ManifestType, EquatableArray<string> DependsOn);

/// <summary>Topologically ordered modules + diagnostics. Null model = not a host assembly.</summary>
internal sealed record HostModel(EquatableArray<ModuleRef> Modules, EquatableArray<DiagnosticInfo> Diagnostics);
