using System.Buffers;
using System.Threading.Channels;
using Keel.Metadata;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

public sealed class TelemetryWriterOptions
{
    /// <summary>Flush when this many rows are buffered (default 10 000).</summary>
    public int MaxBatchRows { get; init; } = 10_000;
    /// <summary>Flush at most this long after the first buffered row (default 1 s).</summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Bounded channel capacity; writers wait (backpressure) when it is full (default 100 000).</summary>
    public int Capacity { get; init; } = 100_000;
    /// <summary>Attempts per batch (same deduplication token on every attempt). Default 5.</summary>
    public int MaxAttempts { get; init; } = 5;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(200);
    /// <summary>Called with the row count when a batch is dropped after the last attempt, or (count 1) when a row cannot be encoded.</summary>
    public Action<Exception, int>? OnBatchFailed { get; init; }
}

/// <summary>
/// Buffered, append-only telemetry ingestion: rows go into a bounded <see cref="Channel{T}"/>; a single background loop
/// encodes them with <see cref="RowBinarySink"/> (generated <c>Write</c>, no reflection) and inserts a block when
/// <see cref="TelemetryWriterOptions.MaxBatchRows"/> rows are buffered or <see cref="TelemetryWriterOptions.FlushInterval"/>
/// has passed. Each block has its own <c>insert_deduplication_token</c>, reused on retries so a retried block is stored once.
/// </summary>
public sealed class TelemetryWriter<T> : IAsyncDisposable where T : class, IKeelEntity<T>
{
    private readonly ClickHouseClient _client;
    private readonly TelemetryWriterOptions _options;
    private readonly Channel<Item> _channel;
    private readonly Task _loop;
    private readonly string _table;
    private readonly string[] _columns;
    private long _written;

    private readonly record struct Item(Guid TenantId, T? Row, TaskCompletionSource? Flush);

    public TelemetryWriter(ClickHouseClient client, TelemetryWriterOptions? options = null)
    {
        if (T.Descriptor.Kind != EntityKind.Telemetry)
            throw new ArgumentException($"'{T.Descriptor.Id}' is not a telemetry entity.");
        _client = client;
        _options = options ?? new TelemetryWriterOptions();
        if (_options.MaxBatchRows < 1 || _options.Capacity < 1 || _options.MaxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(options));
        _table = ClickHouseDdl.TableName(T.Descriptor);
        _columns = [.. RowBinarySink.Columns(T.Descriptor)];
        _channel = Channel.CreateBounded<Item>(new BoundedChannelOptions(_options.Capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _loop = Task.Run(RunAsync);
    }

    /// <summary>Rows successfully inserted so far.</summary>
    public long WrittenRows => Interlocked.Read(ref _written);

    public ValueTask WriteAsync(Guid tenantId, T row, CancellationToken cancellationToken = default) =>
        _channel.Writer.WriteAsync(new Item(tenantId, row ?? throw new ArgumentNullException(nameof(row)), null), cancellationToken);

    public bool TryWrite(Guid tenantId, T row) => _channel.Writer.TryWrite(new Item(tenantId, row, null));

    /// <summary>Inserts everything written before this call; completes when the block is stored (or dropped after retries).</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.Writer.WriteAsync(new Item(default, null, done), cancellationToken);
        await done.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Stops accepting rows, flushes the buffer and waits for the loop.</summary>
    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _loop;
    }

    private async Task RunAsync()
    {
        var reader = _channel.Reader;
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        var row = new ArrayBufferWriter<byte>(256);
        var sink = new RowBinarySink(T.Descriptor, row);
        var pending = new List<TaskCompletionSource>();
        while (await reader.WaitToReadAsync())
        {
            var rows = 0;
            var deadline = DateTime.UtcNow + _options.FlushInterval;
            var flushNow = false;
            while (rows < _options.MaxBatchRows && !flushNow)
            {
                while (rows < _options.MaxBatchRows && reader.TryRead(out var item))
                {
                    if (item.Flush is { } f)
                    {
                        pending.Add(f);
                        flushNow = true;
                        break;
                    }
                    if (Encode(sink, row, item)) rows++;
                    buffer.Write(row.WrittenSpan);
                    row.Clear();
                }
                if (flushNow || rows >= _options.MaxBatchRows) break;
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                using var timeout = new CancellationTokenSource(remaining);
                try
                {
                    if (!await reader.WaitToReadAsync(timeout.Token)) break; // completed
                }
                catch (OperationCanceledException)
                {
                    break; // flush interval elapsed
                }
            }
            if (rows > 0) await SendAsync(buffer.WrittenMemory, rows);
            buffer.Clear();
            foreach (var f in pending) f.TrySetResult();
            pending.Clear();
        }
    }

    /// <summary>Encodes one row into <paramref name="row"/>; a row that cannot be encoded (e.g. more decimal places than the
    /// column scale) is dropped alone and reported, never corrupting the block.</summary>
    private bool Encode(RowBinarySink sink, ArrayBufferWriter<byte> row, Item item)
    {
        try
        {
            sink.BeginRow(item.TenantId);
            item.Row!.Write(sink);
            sink.EndRow();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            sink.AbortRow();
            row.Clear();
            _options.OnBatchFailed?.Invoke(ex, 1);
            return false;
        }
    }

    private async Task SendAsync(ReadOnlyMemory<byte> block, int rows)
    {
        var token = Guid.CreateVersion7().ToString("N");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _client.InsertRowBinaryAsync(_table, _columns, block, token);
                Interlocked.Add(ref _written, rows);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or ClickHouseException or TaskCanceledException)
            {
                if (attempt >= _options.MaxAttempts)
                {
                    _options.OnBatchFailed?.Invoke(ex, rows);
                    return;
                }
                await Task.Delay(_options.RetryDelay * attempt);
            }
        }
    }
}
