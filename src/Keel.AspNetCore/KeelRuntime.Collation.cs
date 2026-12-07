using Keel.Data.Postgres.Settings;
using Keel.Runtime.Settings;
using Keel.Runtime.Text;

namespace Keel.AspNetCore;

/// <summary>
/// User-facing text sort order (<c>ui.sortOrder</c>): the ICU collations of the PostgreSQL server are read once per process (retried
/// after a minute when the database was unreachable) and the formatting locale picks one (<see cref="SortCollations.For"/>).
/// </summary>
public sealed partial class KeelRuntime
{
    private static readonly IReadOnlySet<string> NoCollations = new HashSet<string>(StringComparer.Ordinal);
    private readonly SemaphoreSlim _collationGate = new(1, 1);
    private IReadOnlySet<string>? _collations;
    private long _collationRetryAt;

    /// <summary>The ICU collation that sorts text for <paramref name="formatLocale"/>, or null (code point order): when
    /// <c>ui.sortOrder</c> is <c>codepoint</c>, PostgreSQL is not configured, or the server has no ICU collations.</summary>
    internal async ValueTask<string?> SortCollationAsync(string formatLocale, string? sortOrder, CancellationToken ct)
    {
        if (sortOrder == SortCollations.CodePoint || Options.PostgresConnectionString is null) return null;
        return SortCollations.For(formatLocale, await IcuCollationsAsync(ct));
    }

    private async ValueTask<IReadOnlySet<string>> IcuCollationsAsync(CancellationToken ct)
    {
        if (_collations is { } known) return known;
        if (Time.GetTimestamp() < Volatile.Read(ref _collationRetryAt)) return NoCollations;
        await _collationGate.WaitAsync(ct);
        try
        {
            if (_collations is { } again) return again;
            try { return _collations = await PgCollations.IcuAsync(Postgres.DataSource, ct); }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                Volatile.Write(ref _collationRetryAt, Time.GetTimestamp() + 60 * Time.TimestampFrequency);
                LogCollations(Logger, ex);
                return NoCollations;
            }
        }
        finally
        {
            _collationGate.Release();
        }
    }

    /// <summary>The <c>ui.sortOrder</c> of a caller: user ?? organization ?? app default (locked organization values win).</summary>
    internal string? SortOrderOf(SettingsLayer tenant, SettingsLayer? user) =>
        (tenant.IsLocked(BuiltInSettings.SortOrder) ? null : user?.Values.GetValueOrDefault(BuiltInSettings.SortOrder)?.Text)
        ?? tenant.Values.GetValueOrDefault(BuiltInSettings.SortOrder)?.Text ?? SettingDefaults.GetValueOrDefault(BuiltInSettings.SortOrder)?.Text;

    [Microsoft.Extensions.Logging.LoggerMessage(EventId = 147, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Keel: could not read the ICU collations of PostgreSQL; text sorts in code point order for a minute.")]
    private static partial void LogCollations(Microsoft.Extensions.Logging.ILogger logger, Exception exception);
}
