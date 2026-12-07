using System.Runtime.CompilerServices;

namespace Keel.Generators.Tests;

public static class ModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        DiffEngine.DiffRunner.Disabled = true;
        VerifySourceGenerators.Initialize();
    }
}
