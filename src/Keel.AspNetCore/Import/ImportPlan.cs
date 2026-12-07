using System.Globalization;
using Keel.AspNetCore.Http;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Export;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Import;

/// <summary>A mapped column: its file index, member, converter, reference match mode, the caller's access and whether it is the match column.</summary>
internal sealed record PlanColumn(int Index, MemberDescriptor Member, ImportValueConverter Converter, ReferenceMatch? Match, ImportAccess Access,
    bool IsMatch);

/// <summary>A data row after pass 1: converted cells (by plan column), its match key and whether pass 1 found an error.</summary>
internal sealed class PlanRow(int ordinal, int number, CellResult[] cells)
{
    public int Ordinal { get; } = ordinal;
    public int Number { get; } = number;
    public CellResult[] Cells { get; } = cells;
    public string? MatchKey { get; set; }
    public bool HasError { get; set; }
}

/// <summary>
/// Pass 1 of a preview or commit. <see cref="Build"/> validates the mapping before any streaming (the body reader's codes for members:
/// unknown / unreadable ⇒ 400 Inaccessible, ReadOnly / state member / not writable ⇒ 403; index and shape problems ⇒ 400
/// <c>import.badMapping</c>) and resolves the options; <see cref="ScanAsync"/> converts every mapped cell, finds in-file duplicates of the
/// match key and of fully mapped <c>[Unique]</c> keys, and resolves reference texts with the caller's view (<see cref="ReferenceResolver"/>).
/// </summary>
internal sealed class ImportPlan
{
    private ImportPlan(EntityDescriptor entity, List<PlanColumn> columns, ImportValueOptions options, string canonical)
    {
        Entity = entity;
        Columns = columns;
        Options = options;
        Canonical = canonical;
        Match = columns.Find(c => c.IsMatch);
    }

    public EntityDescriptor Entity { get; }
    public List<PlanColumn> Columns { get; }
    /// <summary>The match column (the key = by id, or the readable <c>[ImportKey]</c>); null: every row creates.</summary>
    public PlanColumn? Match { get; }
    public ImportValueOptions Options { get; }
    public string Canonical { get; }
    public List<PlanRow> Rows { get; } = [];
    public ImportReport Report { get; } = new();

    public bool MatchById => Match is { Member.IsKey: true };

    public static ImportPlan Build(KeelCall call, EntityDescriptor entity, LoadedSheet sheet, ImportMappingRequest mapping, bool csv)
    {
        var registry = call.Runtime.Registry;
        var p = call.Permissions.For(entity);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var indexes = new HashSet<int>();
        var members = new HashSet<MemberDescriptor>(ReferenceEqualityComparer.Instance);
        var pending = new List<(ImportColumnMapping Column, MemberDescriptor Member, ReferenceMatch? Match, ImportAccess Access, bool MatchCandidate)>();
        foreach (var c in mapping.Columns)
        {
            var key = c.Index.ToString(CultureInfo.InvariantCulture);
            if (c.Index >= sheet.Headers.Length) { errors[key] = ["The column does not exist in the file."]; continue; }
            if (!indexes.Add(c.Index)) { errors[key] = ["The column is mapped twice."]; continue; }
            if (c.Member is null) continue;
            var m = entity.FindMember(c.Member);
            if (m is null || m.IsKey && !p.CanReadMember(m.Index)) throw KeelQueryException.Inaccessible(Clip64(c.Member));
            var access = ImportRules.Access(p, m);
            var readable = p.CanReadMember(m.Index);
            var candidate = m.IsKey || (ReferenceEquals(entity.ImportKey, m) && readable);
            if (!candidate)
            {
                if (access == ImportAccess.None && !readable) throw KeelQueryException.Inaccessible(Clip64(c.Member));
                if (m.ReadOnly) throw KeelForbiddenException.ForMember(MessageCodes.ReadOnlyMember, m);
                if (access == ImportAccess.None && p.IsStateMember(m.Index)) throw KeelForbiddenException.ForMember(MessageCodes.StateMember, m);
                if (access == ImportAccess.None) throw KeelForbiddenException.ForMember(MessageCodes.ForbiddenMember, m);
            }
            if (!members.Add(m)) { errors[key] = ["Another column already maps to this field."]; continue; }
            ReferenceMatch? match = null;
            if (m.ReferenceEntityId is not null && !m.IsKey)
            {
                if (ImportRules.ParseMatch(c.Match) is not { } mode) { errors[key] = ["Choose how the values are matched (display, key or id)."]; continue; }
                if (!ImportRules.MatchModes(registry, call.Permissions, m).Contains(mode))
                    throw KeelQueryException.Inaccessible(FieldResolverName(m) + "." + ImportRules.Name(mode));
                match = mode;
            }
            else if (c.Match is not null) { errors[key] = ["Only reference columns have a match mode."]; continue; }
            pending.Add((c, m, match, access, candidate));
        }
        // The match column: the key (by id) wins over the [ImportKey]; a non-winning import key column is an ordinary column.
        var keyColumn = pending.FindIndex(x => x.Member.IsKey);
        var importKeyColumn = pending.FindIndex(x => x.MatchCandidate && !x.Member.IsKey);
        var matchAt = keyColumn >= 0 ? keyColumn : importKeyColumn;
        var matchMember = matchAt >= 0 ? pending[matchAt].Member : null;
        if (importKeyColumn >= 0 && matchAt != importKeyColumn && pending[importKeyColumn].Access == ImportAccess.None)
            pending.RemoveAt(importKeyColumn);
        if (!pending.Exists(x => !x.Member.IsKey && (x.Access != ImportAccess.None)))
            errors[""] = ["Map at least one field to import."];
        if (errors.Count > 0) throw new KeelImportException(400, ImportMessageCodes.BadMapping, errors: errors);

        var options = ResolveOptions(call, sheet, mapping, csv, out var numbers, out var dates, out var zone, out var clear);
        var canonical = mapping.Canonical(numbers, dates, zone, clear);
        var catalog = call.Runtime.Catalog;
        var columns = new List<PlanColumn>(pending.Count);
        foreach (var x in pending)
        {
            IEnumerable<(string, string)>? all = null;
            IReadOnlyList<string>? shown = null;
            if (x.Member.DataType == DataType.Enum)
            {
                all = [.. catalog.Locales.Select(catalog.For).SelectMany(t => x.Member.EnumValues.Select(v => (v.Name, t.Enum(x.Member.Id, v))))];
                shown = [.. x.Member.EnumValues.Select(v => call.Text.Enum(x.Member.Id, v))];
            }
            var converter = new ImportValueConverter(x.Member, options, x.Match, all, shown);
            var isMatch = ReferenceEquals(x.Member, matchMember);
            columns.Add(new PlanColumn(x.Column.Index, x.Member, converter, x.Match, x.Access, isMatch));
        }
        columns.Sort((a, b) => a.Index.CompareTo(b.Index));
        var plan = new ImportPlan(entity, columns, options, canonical);
        plan.Report.Locale = call.Locale;
        plan.Report.Mapping = canonical;
        foreach (var c in columns) plan.Report.Columns.Add(new ReportColumn(c.Index, c.Member.Name));
        plan.Warn(call, sheet, p);
        return plan;
    }

    private static string FieldResolverName(MemberDescriptor m) => Runtime.Query.FieldResolver.ReferenceName(m);

    private static ImportValueOptions ResolveOptions(KeelCall call, LoadedSheet sheet, ImportMappingRequest mapping, bool csv, out NumberFormat numbers,
        out DateOrder dates, out string zoneId, out bool clear)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        NumberFormat? n = mapping.NumberFormat is null ? null : CellParser.ParseNumberFormat(mapping.NumberFormat);
        DateOrder? d = mapping.DateFormat is null ? null : CellParser.ParseDateOrder(mapping.DateFormat);
        if (mapping.NumberFormat is not null && n is null) errors["numberFormat"] = ["'numberFormat' must be 'comma' or 'dot'."];
        if (mapping.DateFormat is not null && d is null) errors["dateFormat"] = ["'dateFormat' must be 'dmy', 'mdy' or 'ymd'."];
        if (mapping.EmptyCells is not (null or "keep" or "clear")) errors["emptyCells"] = ["'emptyCells' must be 'keep' or 'clear'."];
        var zone = ExportValues.FindZone(mapping.TimeZone ?? call.TimeZone);
        if (zone is null) errors["timeZone"] = ["Unknown time zone."];
        if (errors.Count > 0) throw new KeelImportException(400, ImportMessageCodes.BadMapping, errors: errors);
        if (n is null || d is null)
        {
            var detected = Detect(sheet, ImportLocale.Resolve(call));
            n ??= detected.Numbers;
            d ??= detected.Dates;
        }
        numbers = n.Value;
        dates = d.Value;
        zoneId = zone!.Id;
        clear = mapping.EmptyCells == "clear";
        return new ImportValueOptions
        {
            Numbers = numbers, Dates = dates, Zone = zone, ClearEmpty = clear, Trim = mapping.Trim, Csv = csv, Date1904 = sheet.Date1904,
        };
    }

    /// <summary>Number and date profile of the sheet's text cells.</summary>
    public static DetectedFormats Detect(LoadedSheet sheet, string locale) =>
        ImportFormatDetector.Detect(sheet.Rows.SelectMany(r => r.Cells).Where(c => c.Kind == CellKind.Text).Select(c => c.Text!), locale);

    private void Warn(KeelCall call, LoadedSheet sheet, EntityPermissions p)
    {
        foreach (var m in Entity.Members)
            if (m.IsRequired && !m.IsKey && ImportRules.Access(p, m).HasFlag(ImportAccess.Create) && !Columns.Exists(c => ReferenceEquals(c.Member, m)))
                Report.Warnings.Add(new(ImportMessageCodes.UnmappedRequired, null, 0,
                    Message(call, ImportMessageCodes.UnmappedRequired, ("member", call.Text.Member(m)))));
        var errorsHeader = HeaderMatcher.Normalize(call.Text.Message(ImportMessageCodes.ErrorsColumn, ImportMessageCodes.English[ImportMessageCodes.ErrorsColumn]));
        for (var i = 0; i < sheet.Headers.Length; i++)
            if (!Columns.Exists(c => c.Index == i) && sheet.Headers[i].Length > 0 && HeaderMatcher.Normalize(sheet.Headers[i]) != errorsHeader)
                Report.Warnings.Add(new(ImportMessageCodes.ColumnIgnored, i, 0, Message(call, ImportMessageCodes.ColumnIgnored, ("column", sheet.Headers[i]))));
    }

    public static string Message(KeelCall call, string code, params ReadOnlySpan<(string Name, string Value)> args) =>
        call.Text.Message(code, MessageCodes.Template(code), args);

    /// <summary>The message of a cell result (member arguments shown as the caller's caption).</summary>
    public static string CellMessage(KeelCall call, MemberDescriptor member, CellResult cell)
    {
        var args = (cell.Args ?? []).Select(a => a.Name == "member" ? (a.Name, call.Text.MemberInMessage(member)) : a).ToArray();
        return Message(call, cell.Code ?? cell.Warning ?? "", args);
    }

    /// <summary>Pass 1: converts, finds in-file duplicates and resolves references.</summary>
    public async Task ScanAsync(KeelCall call, LoadedSheet sheet, CancellationToken ct)
    {
        var warnings = new Dictionary<(string Code, int Column), int>();
        for (var ordinal = 0; ordinal < sheet.Rows.Count; ordinal++)
        {
            var source = sheet.Rows[ordinal];
            var cells = new CellResult[Columns.Count];
            var row = new PlanRow(ordinal, source.Number, cells);
            for (var j = 0; j < Columns.Count; j++)
            {
                var c = Columns[j];
                cells[j] = c.Converter.Convert(source[c.Index]);
                if (cells[j].IsError) Fail(call, row, j, cells[j]);
                else if (cells[j].Warning is { } w) warnings[(w, c.Index)] = warnings.GetValueOrDefault((w, c.Index)) + 1;
            }
            Rows.Add(row);
        }
        foreach (var ((code, column), count) in warnings)
            Report.Warnings.Add(new(code, column, count, Message(call, code)));
        Duplicates(call);
        await ResolveReferencesAsync(call, ct);
    }

    private void Fail(KeelCall call, PlanRow row, int column, CellResult cell)
    {
        row.HasError = true;
        Report.For(row.Number).Add(RowMessages.Column(Columns[column].Index), CellMessage(call, Columns[column].Member, cell), cell.Code);
    }

    private void Fail(KeelCall call, PlanRow row, int? fileColumn, string code, params (string, string)[] args)
    {
        row.HasError = true;
        Report.For(row.Number).Add(RowMessages.Column(fileColumn), Message(call, code, args), code);
    }

    private static string? KeyText(object? value) => value switch
    {
        null => null,
        string s => s,
        Guid g => g.ToString("D"),
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private void Duplicates(KeelCall call)
    {
        if (Match is { } match)
        {
            var at = Columns.IndexOf(match);
            var first = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in Rows)
            {
                if (row.Cells[at] is not { IsError: false, Supplied: true, Value: { } v } || KeyText(v) is not { } key) continue;
                if (first.TryGetValue(key, out var earlier))
                    Fail(call, row, match.Index, ImportMessageCodes.DuplicateKey, ("member", call.Text.Member(match.Member)),
                        ("value", match.Member.Sensitive ? "…" : key), ("row", earlier.ToString(CultureInfo.InvariantCulture)));
                else
                {
                    first[key] = row.Number;
                    row.MatchKey = key;
                }
            }
        }
        foreach (var unique in Entity.UniqueKeys)
        {
            var at = unique.Members.Select(n => Columns.FindIndex(c => c.Member.Name == n)).ToArray();
            if (at.Any(i => i < 0) || (at.Length == 1 && Columns[at[0]].IsMatch)) continue;
            var first = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in Rows)
            {
                var parts = new string[at.Length];
                var complete = true;
                for (var k = 0; k < at.Length && complete; k++)
                    complete = row.Cells[at[k]] is { IsError: false, Supplied: true, Value: { } v } && (parts[k] = KeyText(v) ?? "") is not null;
                if (!complete) continue;
                var tuple = string.Join('\u001f', parts);
                if (first.TryGetValue(tuple, out var earlier))
                    Fail(call, row, null, ImportMessageCodes.DuplicateUnique,
                        ("members", string.Join(", ", at.Select(i => call.Text.Member(Columns[i].Member)))), ("row", earlier.ToString(CultureInfo.InvariantCulture)));
                else first[tuple] = row.Number;
            }
        }
    }

    private async Task ResolveReferencesAsync(KeelCall call, CancellationToken ct)
    {
        var registry = call.Runtime.Registry;
        var limits = call.Runtime.Options.Import.Limits;
        var resolver = new ReferenceResolver(call.Runtime, call.Permissions, call.Context);
        for (var j = 0; j < Columns.Count; j++)
        {
            var c = Columns[j];
            if (c.Match is not (ReferenceMatch.Display or ReferenceMatch.Key) || registry.Find(c.Member.ReferenceEntityId!) is not { } target
                || ImportRules.MatchMember(target, c.Match.Value) is not { } leaf)
                continue;
            var texts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Rows)
                if (row.Cells[j] is { IsError: false, Value: string s }) texts.Add(s);
            if (texts.Count > limits.MaxReferenceValues)
                throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "referenceValues"));
            if (texts.Count == 0) continue;
            var resolved = await resolver.ResolveAsync(target, leaf, texts, ct);
            var alternative = c.Match == ReferenceMatch.Display && target.ImportKey is { } ik ? call.Text.Member(ik) : "Id";
            foreach (var row in Rows)
            {
                if (row.Cells[j] is not { IsError: false, Value: string s }) continue;
                var r = resolved.GetValueOrDefault(s, ResolvedReference.NotFound);
                if (r.Id is { } id) row.Cells[j] = CellResult.Of(id);
                else
                {
                    row.Cells[j] = r.Ambiguous
                        ? CellResult.Error(ImportMessageCodes.ReferenceAmbiguous, ("value", Clip(s)), ("entity", call.Text.Entity(target)), ("alternative", alternative))
                        : CellResult.Error(ImportMessageCodes.ReferenceNotFound, ("value", Clip(s)), ("entity", call.Text.Entity(target)));
                    Fail(call, row, j, row.Cells[j]);
                }
            }
        }
    }

    private static string Clip(string s) => s.Length > 80 ? s[..80] + "…" : s;
    private static string Clip64(string s) => s.Length > 64 ? s[..64] : s;
}
