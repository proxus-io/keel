namespace Keel.Runtime.I18n;

/// <summary>Message codes of the alarm API (problem <c>"code"</c>) with their English and Turkish templates.</summary>
public static class AlarmMessageCodes
{
    public const string Forbidden = "keel.forbidden.alarms";
    public const string Closed = "keel.alarms.closed";
    public const string NotShelved = "keel.alarms.notShelved";
    /// <summary>Caption of the default <c>tab:Alarms</c> on detail views of scope entities.</summary>
    public const string Tab = "keel.view.alarms";

    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "You may not acknowledge, shelve or comment this alarm.",
        [Closed] = "The alarm is closed.",
        [NotShelved] = "The alarm is not shelved.",
        [Tab] = "Alarms",
    };

    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "Bu alarmı onaylama, rafa kaldırma veya yorumlama izniniz yok.",
        [Closed] = "Alarm kapatıldı.",
        [NotShelved] = "Alarm rafta değil.",
        [Tab] = "Alarmlar",
    };
}
