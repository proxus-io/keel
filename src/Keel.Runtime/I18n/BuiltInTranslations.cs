using Keel.I18n;

namespace Keel.Runtime.I18n;

/// <summary>Framework texts: <c>msg:</c> codes (<see cref="MessageCodes"/>) and the default navigation group, in English and Turkish.</summary>
public static class BuiltInTranslations
{
    private static readonly Dictionary<string, string> Turkish = new(StringComparer.Ordinal)
    {
        [MessageCodes.Required] = "'{member}' alanı zorunludur.",
        [MessageCodes.NotNull] = "'{member}' alanı boş olamaz.",
        [MessageCodes.NotStorable] = "'{member}' alanı için geçersiz değer: metin NUL (U+0000) karakteri veya eşleşmemiş UTF-16 vekil karakteri içeremez.",
        [MessageCodes.MaxLength] = "'{member}' alanı en fazla {max} karakter olabilir.",
        [MessageCodes.TimeZone] = "'{member}' alanı Europe/Istanbul gibi bir IANA saat dilimi olmalıdır{max}.",
        [MessageCodes.WorkCalendarName] = "'{member}' alanı bir çalışma takvimi adı olmalıdır (bir harf, ardından harf, rakam, '_' veya '-').",
        [MessageCodes.Range] = "'{member}' alanı {min} ile {max} arasında olmalıdır.",
        [MessageCodes.Finite] = "'{member}' alanı sonlu bir sayı olmalıdır.",
        [MessageCodes.Scale] = "'{member}' alanı en fazla {scale} ondalık basamak içerebilir.",
        [MessageCodes.OutOfRange] = "'{member}' alanı izin verilen aralığın dışında.",
        [MessageCodes.Unique] = "{member} benzersiz olmalıdır.",
        [MessageCodes.UniqueCombination] = "{members} birleşimi benzersiz olmalıdır.",
        [MessageCodes.DataSource] = "Seçilen {member} izin verilen değerlerden biri değil.",
        [MessageCodes.ValidationFailed] = "Bir veya daha fazla doğrulama hatası oluştu.",
        [MessageCodes.MissingReference] = "Başvurulan bir kayıt mevcut değil veya hâlâ başvuruluyor.",
        [MessageCodes.ForbiddenCreate] = "'{entity}' oluşturma izniniz yok.",
        [MessageCodes.ForbiddenWrite] = "'{entity}' düzenleme izniniz yok.",
        [MessageCodes.ForbiddenDelete] = "'{entity}' silme izniniz yok.",
        [MessageCodes.ForbiddenRead] = "'{entity}' okuma izniniz yok.",
        [MessageCodes.ForbiddenMember] = "'{member}' alanı yazılabilir değil.",
        [MessageCodes.ReadOnlyMember] = "'{member}' alanı salt okunurdur.",
        [MessageCodes.ForbiddenExport] = "'{entity}' dışa aktarma izniniz yok.",
        [MessageCodes.ForbiddenHistory] = "'{entity}' geçmişini görüntüleme izniniz yok.",
        [MessageCodes.ForbiddenAction] = "'{action}' çalıştırma izniniz yok.",
        [MessageCodes.StateMember] = "'{member}' yalnızca geçişleriyle değiştirilebilir.",
        [MessageCodes.AutoNumberMember] = "'{member}' otomatik olarak numaralandırılır.",
        [MessageCodes.TreeCycle] = "'{entity}' kendisinin ya da alt öğelerinden birinin altına taşınamaz.",
        [MessageCodes.TreeDepth] = "'{entity}' ağacı en fazla {max} düzey derinliğinde olabilir.",
        [MessageCodes.ReasonRequired] = "'{action}' için bir gerekçe girin.",
        [MessageCodes.NotFound] = "Bulunamadı.",
        [MessageCodes.Concurrency] = "Bu kayıt başka bir kullanıcı tarafından değiştirildi. Kaydı yeniden yükleyip değişikliklerinizi tekrar uygulayın.",
        [MessageCodes.Timeout] = "İstek çok uzun sürdü ve iptal edildi. Filtreyi daraltın veya daha sonra tekrar deneyin.",
        [MessageCodes.ExportTooManyRows] = "Dışa aktarma {max} satırla sınırlıdır; filtreyi daraltın.",
        [MessageCodes.FileInvalid] = "Dosya mevcut değil.",
        [MessageCodes.FileRejected] = "Dosya reddedildi.",
        [MessageCodes.FileTooLarge] = "Dosya {max} bayt sınırını aşıyor.",
        [MessageCodes.FileType] = "Bu dosya türüne izin verilmiyor.",
        [MessageCodes.AttachmentLimit] = "En fazla {max} ek eklenebilir.",
        [MessageCodes.HistoryTab] = "Geçmiş",
        [MessageCodes.TrendsTab] = "Eğilimler",
        [MessageCodes.AttachmentsTab] = "Ekler",
        [MessageCodes.ForbiddenSecurityTools] = "Güvenlik araçları yönetici rolü gerektirir.",
        [MessageCodes.ViewAsReadOnly] = "Başka bir rol olarak görüntüleme salt okunurdur.",
        [MessageCodes.ViewAsInvalid] = "Rol olarak görüntüleme oturumu geçerli değil.",
        [MessageCodes.ForbiddenBranding] = "Marka ayarlarını değiştirme izniniz yok.",
        [MessageCodes.BrandingColor] = "Rengi #rrggbb biçiminde girin.",
        [MessageCodes.BrandingChoice] = "'{value}' izin verilen bir değer değil.",
        [MessageCodes.BrandingText] = "Kontrol karakteri içermeyen en fazla {max} karakter girin.",
        [MessageCodes.BrandingImage] = "PNG, JPEG veya WebP görüntüsü yükleyin.",
        [MessageCodes.ForbiddenBulkEdit] = "'{entity}' kayıtlarını toplu düzenleme izniniz yok.",
        [MessageCodes.BulkTooManyRows] = "Toplu değişiklik en fazla {max} kayıtla sınırlıdır; seçimi daraltın.",
        [MessageCodes.BulkNotEligible] = "'{member}' toplu olarak değiştirilemez.",
        [MessageCodes.BulkConcurrent] = "Başka bir toplu değişiklik sürüyor; biraz sonra yeniden deneyin.",
        [MessageCodes.BulkNotFound] = "Kayıt yok ya da erişilebilir değil.",
        [MessageCodes.BulkNotWritable] = "Bu kaydı değiştirme izniniz yok.",
        [MessageCodes.ForbiddenSettings] = "Kuruluşun varsayılan ayarlarını değiştirme izniniz yok.",
        [MessageCodes.ForbiddenObjectSets] = "Nesne kümelerini kuruluşla paylaşma izniniz yok.",
        [MessageCodes.SettingsUnknown] = "Bilinmeyen ayar.",
        [MessageCodes.SettingsChoice] = "'{value}' izin verilen bir değer değil.",
        [MessageCodes.SettingsRange] = "{min} ile {max} arasında bir tam sayı girin.",
        [MessageCodes.SettingsScope] = "Bu ayar bu düzeyde saklanamaz.",
        [MessageCodes.SettingsLocked] = "Kuruluşunuz bu ayarı kilitledi.",
    };

    /// <summary>The built-in sets (<c>en</c>, <c>tr</c>); the lowest translation layer.</summary>
    public static IReadOnlyList<TranslationSet> All { get; } =
    [
        new("en", [.. MessageCodes.English.Concat(ImportMessageCodes.English).Concat(UserMessageCodes.English).Concat(AlarmMessageCodes.English).Concat(AiMessageCodes.English).Concat(GraphMessageCodes.English).Concat(SeriesMessageCodes.English).Concat(ScheduleMessageCodes.English).Select(kv => new TranslationEntry("msg:" + kv.Key, kv.Value)),
            new("nav:Default", "Default")]),
        new("tr", [.. Turkish.Concat(ImportMessageCodes.Turkish).Concat(UserMessageCodes.Turkish).Concat(AlarmMessageCodes.Turkish).Concat(AiMessageCodes.Turkish).Concat(GraphMessageCodes.Turkish).Concat(SeriesMessageCodes.Turkish).Concat(ScheduleMessageCodes.Turkish).Select(kv => new TranslationEntry("msg:" + kv.Key, kv.Value)),
            new("nav:Default", "Genel")]),
    ];

    /// <summary>The message codes with a Turkish text (completeness test).</summary>
    public static IEnumerable<string> TurkishCodes => Turkish.Keys.Concat(ImportMessageCodes.Turkish.Keys).Concat(UserMessageCodes.Turkish.Keys).Concat(AlarmMessageCodes.Turkish.Keys).Concat(AiMessageCodes.Turkish.Keys).Concat(ScheduleMessageCodes.Turkish.Keys);
}
