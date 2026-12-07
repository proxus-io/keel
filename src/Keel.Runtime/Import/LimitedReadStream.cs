using Keel.Runtime.I18n;

namespace Keel.Runtime.Import;

/// <summary>Inflated bytes read from one archive, shared by its <see cref="LimitedReadStream"/>s.</summary>
internal sealed class InflatedBytes(long max)
{
    public long Total { get; private set; }

    public void Add(int count)
    {
        Total += count;
        if (Total > max) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "uncompressedSize"));
    }
}

/// <summary>
/// Read-only wrapper of an inflating stream that counts the bytes actually produced (ZIP headers can lie about sizes): past
/// <c>maxBytes</c> for this part, or past the archive-wide budget, it throws 400 <c>import.limitExceeded</c> (<c>uncompressedSize</c>).
/// This bounds deflate bombs, overlapping-entry and quine archives whatever their declared sizes.
/// </summary>
internal sealed class LimitedReadStream(Stream inner, long maxBytes, InflatedBytes archive) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _read; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Count(int n)
    {
        _read += n;
        if (_read > maxBytes) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "uncompressedSize"));
        archive.Add(n);
        return n;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
