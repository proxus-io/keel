using System.Collections.Frozen;

namespace Keel.Runtime.Time;

/// <summary>
/// Windows ↔ IANA time zone ids from the embedded CLDR table (<see cref="CldrVersion"/>). Hosts run with invariant globalization, where
/// <see cref="TimeZoneInfo.TryConvertWindowsIdToIanaId(string, out string?)"/> has no ICU data, so the mapping is compiled in.
/// </summary>
internal static partial class WindowsZones
{
    private static readonly (string Windows, string Iana)[] Map = CreateMap();

    private static readonly FrozenDictionary<string, string> ToIanaMap =
        Map.ToFrozenDictionary(m => m.Windows, m => m.Iana, StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> ToWindowsMap = Map
        .GroupBy(m => m.Iana, StringComparer.Ordinal)
        .ToFrozenDictionary(g => g.Key, g => g.First().Windows, StringComparer.Ordinal);

    /// <summary>The default IANA id of Windows id <paramref name="windowsId"/> (case-insensitive); null when it is not one.</summary>
    public static string? ToIana(string windowsId) => ToIanaMap.GetValueOrDefault(windowsId);

    /// <summary>The Windows id whose default zone is <paramref name="ianaId"/>; null when none (Windows hosts without ICU).</summary>
    public static string? ToWindows(string ianaId) => ToWindowsMap.GetValueOrDefault(ianaId);

    /// <summary>Number of mapped Windows ids.</summary>
    public static int Count => ToIanaMap.Count;
}
