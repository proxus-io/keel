using System.Security.Cryptography;
using Keel.AspNetCore.Files;
using Keel.Runtime.Files;

namespace Keel.AspNetCore.Tests;

/// <summary>Filesystem blob store: atomic writes, hashing, size limit without leftovers, tenant-scoped GUID paths, idempotent delete.</summary>
public sealed class FileSystemBlobStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "keel-blobs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Put_Read_Delete_RoundTrip_WithSha256()
    {
        var store = new FileSystemBlobStore(root);
        var key = new BlobKey(Guid.NewGuid(), Guid.CreateVersion7());
        var bytes = RandomNumberGenerator.GetBytes(200_000);
        var written = await store.PutAsync(key, new MemoryStream(bytes), maxBytes: 200_000, Ct);
        Assert.Equal(200_000, written.Size);
        Assert.Equal(SHA256.HashData(bytes), written.Sha256);

        await using (var read = await store.OpenReadAsync(key, Ct))
        {
            using var copy = new MemoryStream();
            await read!.CopyToAsync(copy, Ct);
            Assert.Equal(bytes, copy.ToArray());
        }
        var path = store.PathOf(key);
        Assert.StartsWith(Path.Combine(store.Root, key.TenantId.ToString("N")) + Path.DirectorySeparatorChar, path, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));

        await store.DeleteAsync(key, Ct);
        await store.DeleteAsync(key, Ct); // idempotent
        Assert.Null(await store.OpenReadAsync(key, Ct));
        Assert.Null(await store.OpenReadAsync(new BlobKey(Guid.NewGuid(), Guid.NewGuid()), Ct)); // missing folder too
    }

    [Fact]
    public async Task Oversized_Throws413_AndLeavesNoBlobOrTempFile()
    {
        var store = new FileSystemBlobStore(root);
        var key = new BlobKey(Guid.NewGuid(), Guid.CreateVersion7());
        var ex = await Assert.ThrowsAsync<KeelFileTooLargeException>(async () =>
            await store.PutAsync(key, new NonSeekable(new byte[300_000]), maxBytes: 100_000, Ct));
        Assert.Equal(413, ex.StatusCode);
        Assert.Null(await store.OpenReadAsync(key, Ct));
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ReplacingABlob_IsAtomic_AndTenantsNeverShareAPath()
    {
        var store = new FileSystemBlobStore(root);
        var file = Guid.CreateVersion7();
        var a = new BlobKey(Guid.NewGuid(), file);
        var b = new BlobKey(Guid.NewGuid(), file);
        await store.PutAsync(a, new MemoryStream("A"u8.ToArray()), 10, Ct);
        await store.PutAsync(b, new MemoryStream("B"u8.ToArray()), 10, Ct);
        Assert.NotEqual(store.PathOf(a), store.PathOf(b));
        await store.PutAsync(a, new MemoryStream("A2"u8.ToArray()), 10, Ct);
        Assert.Equal("A2", await File.ReadAllTextAsync(store.PathOf(a), Ct));
        Assert.Equal("B", await File.ReadAllTextAsync(store.PathOf(b), Ct));
    }

    [Fact]
    public void Paths_StayBelowTheRoot_ForEveryKey()
    {
        var store = new FileSystemBlobStore(Path.Combine(root, "x", "..", "store"));
        Assert.Equal(Path.Combine(root, "store"), store.Root);
        for (var i = 0; i < 100; i++)
            Assert.StartsWith(store.Root + Path.DirectorySeparatorChar, store.PathOf(new BlobKey(Guid.NewGuid(), Guid.NewGuid())), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new FileSystemBlobStore(" "));
    }

    /// <summary>A body without a known length (chunked upload): the limit is enforced while streaming.</summary>
    private sealed class NonSeekable(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }
}
