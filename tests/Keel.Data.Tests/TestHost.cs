using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Data.Tests;
using Keel.Generated;

// The test assembly is a Keel host (Inventory, Telemetry, Security, Probe) and shares one container of each database.
[assembly: Keel.KeelHost]
[assembly: AssemblyFixture(typeof(PostgresFixture))]
[assembly: AssemblyFixture(typeof(ClickHouseFixture))]

namespace Keel.Data.Tests;

public static class TestHost
{
    public static readonly ModelRegistry Registry = new(KeelModules.All);
    public static readonly SecurityEngine Engine = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);
    public static readonly SqlCompilerOptions Options = new() { CursorKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)] };
    public static readonly SqlCompiler Pg = new(Registry, PostgresDialect.Instance, Options);
    public static readonly SqlCompiler Ch = new(Registry, ClickHouseDialect.Instance, Options);
    public static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);

    public static EntityPermissions As(EntityDescriptor entity, params string[] roles) => Engine.For(roles).For(entity);
    public static EntityPermissions Admin(EntityDescriptor entity) => As(entity, SampleRoles.Administrator);

    /// <summary>A fresh tenant (and user) per test keeps tests independent inside the shared databases.</summary>
    public static CriteriaContext NewContext(Guid? userId = null) => new(userId ?? Guid.CreateVersion7(), Guid.CreateVersion7(), Now);

    /// <summary>Scratch directory for generated files (KEEL_TEST_SCRATCH, else under the test output directory).</summary>
    public static string Scratch(string name)
    {
        var root = Environment.GetEnvironmentVariable("KEEL_TEST_SCRATCH") is { Length: > 0 } s ? s : Path.Combine(AppContext.BaseDirectory, "scratch");
        var path = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Runs <paramref name="write"/> against a Utf8JsonWriter and returns the parsed document.</summary>
    public static async Task<JsonDocument> Json(Func<Utf8JsonWriter, Task> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        await using (var writer = new Utf8JsonWriter(buffer)) await write(writer);
        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    public static string Text(JsonElement e) => e.GetRawText();

    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
}
