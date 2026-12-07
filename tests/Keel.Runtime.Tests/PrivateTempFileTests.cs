using Keel.Runtime.Files;

namespace Keel.Runtime.Tests;

/// <summary>Security review http-8: export temp files are created owner-only (0600) in the shared temp directory and deleted on close.</summary>
public sealed class PrivateTempFileTests
{
    [Fact]
    public async Task Create_IsOwnerOnly_AndDeletedOnDispose()
    {
        string path;
        await using (var file = PrivateTempFile.Create("keel-test-", ".bin"))
        {
            path = file.Name;
            await file.WriteAsync("secret"u8.ToArray(), TestContext.Current.CancellationToken);
            Assert.StartsWith(Path.GetTempPath(), path, StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        Assert.False(File.Exists(path));
    }
}
