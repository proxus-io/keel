using System.Security.Cryptography;
using Keel.Runtime.Files;

namespace Keel.AspNetCore.Files;

/// <summary>
/// <see cref="IBlobStore"/> on a local (or mounted) directory, <c>Keel:Files:Root</c>. Paths are <c>root/{tenant:N}/{id[..2]}/{id:N}</c>,
/// built only from GUIDs. Writes go to a unique <c>*.tmp</c> file that is moved into place when complete (atomic on one volume), so
/// readers never see a partial blob and an oversized upload leaves nothing behind.
/// </summary>
public sealed class FileSystemBlobStore : IBlobStore
{
    private const int BufferSize = 81920;
    private readonly string root;

    public FileSystemBlobStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.GetFullPath(root);
    }

    public string Root => root;

    /// <summary>Absolute path of a blob (always below <see cref="Root"/>: the key holds only hex digits and '/').</summary>
    public string PathOf(BlobKey key)
    {
        var path = Path.GetFullPath(Path.Combine(root, key.RelativePath));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Blob path escapes the store root."); // unreachable: defense in depth
        return path;
    }

    public async ValueTask<BlobWritten> PutAsync(BlobKey key, Stream content, long maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var target = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    size += read;
                    if (size > maxBytes) throw new KeelFileTooLargeException(maxBytes);
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                await file.FlushAsync(ct).ConfigureAwait(false);
            }
            File.Move(temp, target, overwrite: true);
            return new BlobWritten(size, hash.GetHashAndReset());
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public ValueTask<Stream?> OpenReadAsync(BlobKey key, CancellationToken ct)
    {
        var path = PathOf(key);
        try
        {
            Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferSize, FileOptions.Asynchronous);
            return ValueTask.FromResult<Stream?>(stream);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ValueTask.FromResult<Stream?>(null);
        }
    }

    public ValueTask DeleteAsync(BlobKey key, CancellationToken ct)
    {
        TryDelete(PathOf(key));
        return ValueTask.CompletedTask;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // nothing to delete
        }
    }
}
