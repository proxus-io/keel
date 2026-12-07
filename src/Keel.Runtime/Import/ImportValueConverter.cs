using System.Globalization;
using Keel.Metadata;
using Keel.Runtime.Data;
using Keel.Runtime.Export;
using Keel.Runtime.I18n;
using Keel.Runtime.Text;

namespace Keel.Runtime.Import;

/// <summary>Value options of an import run (from the mapping's <c>options</c>).</summary>
public sealed record ImportValueOptions
{
    public NumberFormat Numbers { get; init; }
    public DateOrder Dates { get; init; }
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;
    /// <summary>Empty cells write null (<c>clear</c>) instead of leaving the member unchanged / defaulted (<c>keep</c>).</summary>
    public bool ClearEmpty { get; init; }
    public bool Trim { get; init; } = true;
    /// <summary>CSV: a leading <c>'</c> before formula-like text (Keel's export guard) is removed.</summary>
    public bool Csv { get; init; }
    public bool Date1904 { get; init; }
}

/// <summary>
/// The result of converting one cell: not supplied (empty cell, keep mode), a value in the row value convention of
/// <see cref="Query.TypedValue.FromObject"/>, or an error (<see cref="Code"/> + arguments). <see cref="Warning"/> is a non-blocking code.
/// </summary>
public readonly record struct CellResult(bool Supplied, object? Value, string? Code = null, (string Name, string Value)[]? Args = null,
    string? Warning = null)
{
    public static readonly CellResult NotSupplied = new(false, null);
    public bool IsError => Code is not null;
    public static CellResult Of(object? value, string? warning = null) => new(true, value, Warning: warning);
    public static CellResult Error(string code, params (string, string)[] args) => new(true, null, code, args);
}

/// <summary>
/// Converts cells of one mapped column to the member's type (pure; no database). Text cells are trimmed (option) and un-guarded (CSV);
/// XLSX numbers and booleans are typed. After conversion the member's annotations (<see cref="MemberRules"/>: length, range, scale,
/// storable text) are checked immediately; the session validates again anyway. Messages of <c>[Sensitive]</c> members never quote the
/// value. Reference columns convert to the lookup text (display / key) or a GUID (id); <c>ReferenceResolver</c> does the rest.
/// </summary>
public sealed class ImportValueConverter
{
    private readonly MemberDescriptor _member;
    private readonly ImportValueOptions _options;
    private readonly Dictionary<string, int>? _enum;
    private readonly string? _enumList;
    private readonly ReferenceMatch? _match;

    /// <param name="enumCaptions">Enum: every locale's caption per value name (for matching), and the caller's captions (for messages).</param>
    public ImportValueConverter(MemberDescriptor member, ImportValueOptions options, ReferenceMatch? match = null,
        IEnumerable<(string Name, string Caption)>? enumCaptions = null, IReadOnlyList<string>? callerEnumCaptions = null)
    {
        _member = member;
        _options = options;
        _match = member.ReferenceEntityId is null ? null : match ?? ReferenceMatch.Id;
        if (member.DataType == DataType.Enum)
        {
            _enum = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var v in member.EnumValues)
            {
                _enum.TryAdd(Key(v.Name), (int)v.Value);
                _enum.TryAdd(Key(v.Caption), (int)v.Value);
            }
            foreach (var (name, caption) in enumCaptions ?? [])
                if (member.EnumValues.FirstOrDefault(v => v.Name == name) is { } ev) _enum.TryAdd(Key(caption), (int)ev.Value);
            var shown = callerEnumCaptions ?? [.. member.EnumValues.Select(v => v.Caption)];
            _enumList = string.Join(", ", shown.Take(10)) + (shown.Count > 10 ? ", …" : "");
        }
    }

    public MemberDescriptor Member => _member;
    public ReferenceMatch? Match => _match;

    /// <summary>The cell text as used for conversion: trimmed (option) and, in CSV, without Keel's <c>'</c> formula guard.</summary>
    public static string Clean(string text, ImportValueOptions options)
    {
        if (options.Trim) text = text.Trim();
        if (options.Csv && text.Length > 1 && text[0] == '\'' && ExportValues.NeedsGuard(text[1..])) text = text[1..];
        return text;
    }

    public CellResult Convert(TabularCell cell)
    {
        if (cell.Kind == CellKind.Error)
            return cell.Formula && cell.Text is null ? CellResult.Error(ImportMessageCodes.FormulaNoValue)
                : CellResult.Error(ImportMessageCodes.CellError, ("value", Clip(cell.Text ?? "")));
        string? text = null;
        if (cell.Kind == CellKind.Text)
        {
            text = Clean(cell.Text ?? "", _options);
            if (text.Length == 0) cell = TabularCell.Empty;
        }
        if (cell.Kind == CellKind.Empty) return _options.ClearEmpty ? CellResult.Of(null) : CellResult.NotSupplied;
        var result = text is not null ? FromText(text) : FromTyped(cell);
        if (result.IsError || result.Value is null) return result;
        if (_member.ReferenceEntityId is null && MemberRules.Violation(_member, result.Value, false) is { } v)
            return new CellResult(true, null, v.Code, [("member", _member.Name), ("max", v.Max ?? ""), ("min", v.Min ?? ""), ("scale", v.Scale ?? "")]);
        return cell.Formula ? result with { Warning = ImportMessageCodes.FormulaValue } : result;
    }

    private CellResult FromText(string text)
    {
        if (_match is { } match)
        {
            if (match != ReferenceMatch.Id) return CellResult.Of(text); // resolved later by text
            return Guid.TryParse(text, out var id) ? CellResult.Of(id) : Fail(ImportMessageCodes.ParseGuid, text);
        }
        switch (_member.DataType)
        {
            case DataType.String:
                return CellResult.Of(text);
            case DataType.Int32:
            case DataType.Int64:
                if (!CellParser.TryInteger(text, _options.Numbers, out var l)) return Fail(ImportMessageCodes.ParseInteger, text);
                return Integer(l, text);
            case DataType.Decimal:
                return CellParser.TryDecimal(text, _options.Numbers, out var dec) ? CellResult.Of(dec) : Fail(ImportMessageCodes.ParseNumber, text);
            case DataType.Double:
                return CellParser.TryDecimal(text, _options.Numbers, out var dd) ? CellResult.Of((double)dd) : Fail(ImportMessageCodes.ParseNumber, text);
            case DataType.Boolean:
                return CellParser.TryBoolean(text, out var b) ? CellResult.Of(b) : Fail(ImportMessageCodes.ParseBoolean, text);
            case DataType.Enum:
                if (_enum!.TryGetValue(Key(text), out var e)) return CellResult.Of(e);
                if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && _member.EnumValues.Any(x => x.Value == n))
                    return CellResult.Of(n);
                return Fail(ImportMessageCodes.ParseEnum, text, ("values", _enumList ?? ""));
            case DataType.Date:
                return CellParser.TryDate(text, _options.Dates, out var date) ? CellResult.Of(date)
                    : Fail(ImportMessageCodes.ParseDate, text, ("format", CellParser.Pattern(_options.Dates)));
            case DataType.DateTime:
                return CellParser.TryDateTime(text, _options.Dates, _options.Zone, out var dt) ? CellResult.Of(dt) : Fail(ImportMessageCodes.ParseDateTime, text);
            case DataType.Guid:
                return Guid.TryParse(text, out var g) ? CellResult.Of(g) : Fail(ImportMessageCodes.ParseGuid, text);
            default:
                return Fail(ImportMessageCodes.ParseNumber, text);
        }
    }

    private CellResult FromTyped(TabularCell cell)
    {
        var shown = cell.Display;
        if (_match is { } match)
            return match == ReferenceMatch.Id ? Fail(ImportMessageCodes.ParseGuid, shown) : CellResult.Of(shown);
        var number = cell.Number;
        var isBool = cell.Kind == CellKind.Boolean;
        switch (_member.DataType)
        {
            case DataType.String:
                return CellResult.Of(isBool ? (number != 0 ? "true" : "false") : shown);
            case DataType.Int32:
            case DataType.Int64:
                if (isBool || number != Math.Floor(number) || Math.Abs(number) > 9.2e18) return Fail(ImportMessageCodes.ParseInteger, shown);
                return Integer((long)number, shown);
            case DataType.Decimal:
                if (isBool) return Fail(ImportMessageCodes.ParseNumber, shown);
                return decimal.TryParse(number.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var dec)
                    ? CellResult.Of(dec) : Fail(ImportMessageCodes.ParseNumber, shown);
            case DataType.Double:
                return isBool ? Fail(ImportMessageCodes.ParseNumber, shown) : CellResult.Of(number);
            case DataType.Boolean:
                if (isBool || number is 0 or 1) return CellResult.Of(number != 0);
                return Fail(ImportMessageCodes.ParseBoolean, shown);
            case DataType.Enum:
                if (!isBool && number == Math.Floor(number) && _member.EnumValues.FirstOrDefault(v => v.Value == (long)number) is { } ev)
                    return CellResult.Of((int)ev.Value);
                return Fail(ImportMessageCodes.ParseEnum, shown, ("values", _enumList ?? ""));
            case DataType.Date:
                if (isBool || !CellParser.TrySerial(number, _options.Date1904, out var day))
                    return Fail(ImportMessageCodes.ParseDate, shown, ("format", CellParser.Pattern(_options.Dates)));
                return CellResult.Of(DateOnly.FromDateTime(day), day.TimeOfDay != TimeSpan.Zero ? ImportMessageCodes.DateFraction : null);
            case DataType.DateTime:
                if (isBool || !CellParser.TrySerial(number, _options.Date1904, out var local) || !CellParser.TryLocal(local, _options.Zone, out var utc))
                    return Fail(ImportMessageCodes.ParseDateTime, shown);
                return CellResult.Of(utc);
            default:
                return Fail(ImportMessageCodes.ParseGuid, shown);
        }
    }

    private CellResult Integer(long value, string text)
    {
        if (_member.DataType == DataType.Int32)
            return value is >= int.MinValue and <= int.MaxValue ? CellResult.Of((int)value) : Fail(ImportMessageCodes.ParseInteger, text);
        return CellResult.Of(value);
    }

    private CellResult Fail(string code, string value, params (string, string)[] more) =>
        CellResult.Error(code, [("value", _member.Sensitive ? "…" : Clip(value)), .. more]);

    private static string Clip(string s) => s.Length > 80 ? s[..80] + "…" : s;

    /// <summary>Folded, without whitespace differences: <c>İ</c>/<c>I</c>/<c>ı</c> all match <c>i</c>.</summary>
    public static string Key(string text) => KeelText.Fold(text.Trim()).Replace('ı', 'i');
}
