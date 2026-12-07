namespace Keel;

/// <summary>
/// Declares the Keel module implemented by this assembly. The generator emits a sealed
/// <see cref="Modules.KeelModuleManifest"/> subclass named <c>{Name}ModuleManifest</c> in the assembly's root
/// namespace and an assembly-level <see cref="KeelModuleManifestAttribute"/> pointing to it.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class KeelModuleAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    /// <summary>Names of modules this module depends on (load/ordering only).</summary>
    public string[]? DependsOn { get; set; }
}

/// <summary>
/// Emitted by the generator. The host generator reads this attribute from referenced assemblies at compile time
/// (symbols, not reflection) and emits <c>KeelModules.All</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class KeelModuleManifestAttribute(Type manifestType) : Attribute
{
    public Type ManifestType { get; } = manifestType;
}

/// <summary>Marks the host (application) assembly. The generator emits <c>Keel.Generated.KeelModules</c> listing all referenced modules.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class KeelHostAttribute : Attribute;

/// <summary>
/// Marks a static method <c>static IEnumerable&lt;Keel.Security.RoleDefinition&gt; M()</c> that contributes roles
/// to its module manifest. Discovered at compile time.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class KeelRolesAttribute : Attribute;
