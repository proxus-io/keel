namespace Keel.Runtime.I18n;

/// <summary>
/// Problem codes of <c>/api/schedules</c> and the texts of scheduled notifications and e-mails (English and Turkish; included in
/// <see cref="BuiltInTranslations.All"/>). Notification texts are rendered per recipient in the recipient's language.
/// </summary>
public static class ScheduleMessageCodes
{
    public const string Forbidden = "schedules.forbidden";
    public const string TooMany = "schedules.tooMany";
    public const string SourceUnavailable = "schedules.sourceUnavailable";
    public const string ReportTitle = "notify.report.title";
    public const string ReportBody = "notify.report.body";
    public const string DashboardTitle = "notify.dashboard.title";
    public const string AlarmDigestTitle = "notify.alarmDigest.title";
    public const string AlarmTitle = "notify.alarm.title";
    public const string ObjectSetTitle = "notify.objectSet.title";
    public const string WatchTitle = "notify.watch.title";
    public const string MailFooter = "notify.mail.footer";
    public const string More = "notify.more";
    public const string FileExpires = "notify.fileExpires";

    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "You may not create or run schedules.",
        [TooMany] = "You already have {max} schedules.",
        [SourceUnavailable] = "The report source is not available to you.",
        [ReportTitle] = "{name}",
        [ReportBody] = "Your scheduled report \"{name}\" of {time} is ready: {file}.",
        [DashboardTitle] = "{name}: key figures",
        [AlarmDigestTitle] = "{name}: {count} open alarm(s)",
        [AlarmTitle] = "{count} new alarm(s): {name}",
        [ObjectSetTitle] = "{count} new in \"{set}\"",
        [WatchTitle] = "{count} status change(s): {name}",
        [MailFooter] = "Sent by the schedule \"{name}\" of {owner}. Manage your schedules and notification settings in the application.",
        [More] = "… and {count} more",
        [FileExpires] = "The file can be downloaded from the notification center until {until}.",
    };

    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "Zamanlama oluşturma veya çalıştırma yetkiniz yok.",
        [TooMany] = "Zaten {max} zamanlamanız var.",
        [SourceUnavailable] = "Rapor kaynağına erişiminiz yok.",
        [ReportTitle] = "{name}",
        [ReportBody] = "\"{name}\" zamanlanmış raporunuz ({time}) hazır: {file}.",
        [DashboardTitle] = "{name}: temel göstergeler",
        [AlarmDigestTitle] = "{name}: {count} açık alarm",
        [AlarmTitle] = "{count} yeni alarm: {name}",
        [ObjectSetTitle] = "\"{set}\" kümesinde {count} yeni kayıt",
        [WatchTitle] = "{count} durum değişikliği: {name}",
        [MailFooter] = "{owner} kullanıcısının \"{name}\" zamanlaması tarafından gönderildi. Zamanlamalarınızı ve bildirim ayarlarınızı uygulamada yönetin.",
        [More] = "… ve {count} tane daha",
        [FileExpires] = "Dosya {until} tarihine kadar bildirim merkezinden indirilebilir.",
    };
}
