using Keel.Runtime.ObjectSets;

namespace Keel.AspNetCore;

public sealed partial class KeelRuntime
{
    /// <summary>Code-declared object sets of the modules (validated at startup; evaluated per caller).</summary>
    public ObjectSetRegistry ObjectSets { get; }
}
