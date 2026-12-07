namespace Keel.Runtime.I18n;

/// <summary>
/// Message codes of natural-language filters (<c>POST /api/ai/filter/{entityId}</c>, problem <c>"code"</c>) with their English and
/// Turkish templates. <see cref="MessageCodes.Template"/> and <see cref="BuiltInTranslations.All"/> include them. The texts never quote
/// model output: the caller sees why the request failed, not what the model produced.
/// </summary>
public static class AiMessageCodes
{
    public const string TextRequired = "ai.textRequired";
    public const string TextTooLong = "ai.textTooLong";
    public const string RateLimited = "ai.rateLimited";
    public const string NoFilter = "ai.noFilter";
    public const string Invalid = "ai.invalid";
    public const string Refused = "ai.refused";
    public const string TooComplex = "ai.tooComplex";
    public const string Busy = "ai.busy";
    public const string Timeout = "ai.timeout";
    public const string Unavailable = "ai.unavailable";

    /// <summary>English templates.</summary>
    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [TextRequired] = "Describe the filter in a few words.",
        [TextTooLong] = "The description is too long (at most {max} characters).",
        [RateLimited] = "Too many requests; try again in a moment.",
        [NoFilter] = "No filter could be derived from the description. Name fields and values shown in this list.",
        [Invalid] = "The suggested filter uses fields or values that are not available to you. Rephrase the description.",
        [Refused] = "The assistant declined this request. Rephrase the description.",
        [TooComplex] = "The description is too complex; split it into a shorter filter.",
        [Busy] = "The assistant is busy; try again in a moment.",
        [Timeout] = "The assistant did not answer in time; try again.",
        [Unavailable] = "The assistant is not available right now.",
    };

    /// <summary>Turkish templates.</summary>
    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [TextRequired] = "Filtreyi birkaç kelimeyle tarif edin.",
        [TextTooLong] = "Açıklama çok uzun (en fazla {max} karakter).",
        [RateLimited] = "Çok fazla istek gönderildi; biraz sonra yeniden deneyin.",
        [NoFilter] = "Açıklamadan bir filtre çıkarılamadı. Bu listede görünen alanları ve değerleri kullanın.",
        [Invalid] = "Önerilen filtre erişiminizde olmayan alanlar veya değerler kullanıyor. Açıklamayı yeniden ifade edin.",
        [Refused] = "Asistan bu isteği reddetti. Açıklamayı yeniden ifade edin.",
        [TooComplex] = "Açıklama çok karmaşık; daha kısa bir filtreye bölün.",
        [Busy] = "Asistan şu anda meşgul; biraz sonra yeniden deneyin.",
        [Timeout] = "Asistan zamanında yanıt vermedi; yeniden deneyin.",
        [Unavailable] = "Asistan şu anda kullanılamıyor.",
    };
}
