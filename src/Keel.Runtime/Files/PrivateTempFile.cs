namespace Keel.Runtime.Files;

/// <summary>
/// A scratch file in the (shared) temp directory that only the current user can open: created new with mode 0600 on Unix (never the
/// umask default, which is typically world-readable), opened exclusively, and deleted when the stream is closed. Used for exports that
/// must be buffered before they are sent (XLSX).
/// </summary>
public static class PrivateTempFile
{
    public static FileStream Create(string prefix, string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N") + extension);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 64 * 1024,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
}
