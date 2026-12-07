using Keel.AspNetCore.Http;
using Keel.Runtime.Import;

namespace Keel.AspNetCore.Import;

/// <summary>
/// The formatting locale the import detector falls back to (number and date profile of a file without evidence): the caller's resolved
/// formatting locale (<see cref="KeelCall.FormatLocale"/>: <c>ui.formatLocale</c> of the user or organization, else
/// <c>X-Keel-Format-Locale</c>, <c>Accept-Language</c>, the UI language), else the UI language when the detector has no rules for it.
/// A German user with an English UI therefore gets comma decimals and day-month-year dates.
/// </summary>
internal static class ImportLocale
{
    public static string Resolve(KeelCall call) => LocaleFormatRules.Parse(call.FormatLocale) is not null ? call.FormatLocale : call.Locale;
}
