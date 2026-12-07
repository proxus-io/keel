using Keel.AspNetCore.Http;
using Keel.Runtime.Import;

namespace Keel.AspNetCore.Import;

/// <summary>
/// The formatting locale the import detector falls back to (number and date profile of a file without evidence): the caller's full
/// BCP-47 formatting locale (<c>X-Keel-Format-Locale</c>, sent by the UI from <c>ui.formatLocale</c> or the browser), else the UI
/// language. A German user with an English UI therefore gets comma decimals and day-month-year dates.
/// </summary>
internal static class ImportLocale
{
    public const string Header = "X-Keel-Format-Locale";

    public static string Resolve(KeelCall call) =>
        call.Http.Request.Headers[Header].ToString() is { Length: > 0 } tag && LocaleFormatRules.Parse(tag) is not null ? tag.Trim() : call.Locale;
}
