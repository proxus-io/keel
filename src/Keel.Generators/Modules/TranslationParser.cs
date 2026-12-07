using Keel.Generators.Common;
using Microsoft.CodeAnalysis.Text;

namespace Keel.Generators.Modules;

/// <summary>One translated text of a module file.</summary>
internal sealed record TranslationEntryModel(string Key, string Text);

/// <summary>A parsed <c>i18n/{locale}.json</c>.</summary>
internal sealed record TranslationFileModel(string Locale, EquatableArray<TranslationEntryModel> Entries);

internal sealed record TranslationFileResult(TranslationFileModel? Model, DiagnosticInfo? Diagnostic);

/// <summary>
/// Reads module translation files (<c>AdditionalFiles</c> under an <c>i18n</c> folder, wired by <c>build/Keel.Generators.props</c>) with
/// the same rules as the runtime's <c>TranslationJson</c>: <c>{"keelI18n":1,"messages":{"key":"text"}}</c>, string texts only, no
/// duplicate keys, a <c>{locale}.json</c> file name (<c>tr</c>, <c>tr-TR</c>), balanced <c>{placeholder}</c> braces. Violations are
/// KEEL028. Keys are checked against the model at host startup (warning event 31), where every module is known.
/// </summary>
internal static class TranslationParser
{
    public static bool IsTranslationFile(string path)
    {
        var normalized = path.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        if (slash <= 0 || !normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
        var folderStart = normalized.LastIndexOf('/', slash - 1) + 1;
        return string.Equals(normalized.Substring(folderStart, slash - folderStart), "i18n", StringComparison.Ordinal);
    }

    public static TranslationFileResult Parse(string path, string? text)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        if (!IsLocale(name)) return Error(path, $"the file name '{name}.json' is not a locale (use e.g. 'tr.json' or 'tr-TR.json')");
        if (text is null) return Error(path, "the file cannot be read");
        object? root;
        try
        {
            var parser = new CriteriaCheck.Parser(text);
            root = parser.ParseValue();
            parser.SkipWhitespace();
            if (!parser.AtEnd) return Error(path, "unexpected text after the JSON value");
        }
        catch (FormatException ex)
        {
            return Error(path, "malformed JSON: " + ex.Message);
        }
        if (root is not List<KeyValuePair<string, object?>> obj) return Error(path, "expected a JSON object");
        var entries = new List<TranslationEntryModel>();
        bool version = false, messages = false;
        foreach (var p in obj)
        {
            switch (p.Key)
            {
                case "keelI18n" when p.Value is decimal d && d == 1m:
                    version = true;
                    break;
                case "messages" when p.Value is List<KeyValuePair<string, object?>> list:
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var m in list)
                    {
                        if (m.Value is not string s) return Error(path, $"the text of '{m.Key}' must be a string");
                        if (m.Key.Length is 0 or > 300) return Error(path, "a key is empty or longer than 300 characters");
                        if (s.Length > 2000) return Error(path, $"the text of '{m.Key}' exceeds 2000 characters");
                        if (!seen.Add(m.Key)) return Error(path, $"duplicate key '{m.Key}'");
                        if (!BalancedPlaceholders(s)) return Error(path, $"the text of '{m.Key}' has an unbalanced '{{' or '}}'");
                        entries.Add(new TranslationEntryModel(m.Key, s));
                    }
                    messages = true;
                    break;
                default:
                    return Error(path, $"unexpected property '{p.Key}' (expected \"keelI18n\": 1 and \"messages\": {{...}})");
            }
        }
        if (!version || !messages) return Error(path, "a translation file needs \"keelI18n\": 1 and \"messages\"");
        return new(new TranslationFileModel(name, new EquatableArray<TranslationEntryModel>(entries)), null);
    }

    private static TranslationFileResult Error(string path, string reason) =>
        new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidTranslationFile,
            new LocationInfo(path, new TextSpan(0, 0), new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 0))),
            System.IO.Path.GetFileName(path), reason));

    private static bool IsLocale(string name)
    {
        var parts = name.Split('-');
        if (parts.Length > 2 || parts[0].Length is < 2 or > 3 || !parts[0].All(c => c is >= 'a' and <= 'z')) return false;
        return parts.Length == 1 || (parts[1].Length == 2 && parts[1].All(c => c is >= 'A' and <= 'Z'));
    }

    private static bool BalancedPlaceholders(string s)
    {
        var open = false;
        foreach (var c in s)
        {
            if (c == '{') { if (open) return false; open = true; }
            else if (c == '}') { if (!open) return false; open = false; }
        }
        return !open;
    }
}
