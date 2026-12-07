using System.Security.Cryptography;

namespace Keel.Runtime.Sql;

public sealed class SqlCompilerOptions
{
    public const int MaxTake = 1000;
    public const int MaxGroups = 1000;
    public const int MaxLookupTake = 50;
    public const int MaxLookupSearchLength = 200;

    /// <summary>
    /// HMAC key (≥ 32 bytes) for keyset cursors. Share one key across all nodes behind a load balancer.
    /// Default: random per process (cursors do not survive restarts or cross nodes).
    /// </summary>
    public byte[] CursorKey { get; init; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>Maximum <c>to - from</c> for raw telemetry rows. Default 31 days.</summary>
    public TimeSpan MaxTelemetryRowRange { get; init; } = TimeSpan.FromDays(31);

    /// <summary>Maximum <c>to - from</c> for grouped telemetry (rollups). Default 366 days.</summary>
    public TimeSpan MaxTelemetryGroupRange { get; init; } = TimeSpan.FromDays(366);
}
