using System.Globalization;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Import;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;

namespace Keel.AspNetCore.Import;

/// <summary>The outcome of resolving one reference text: an id, ambiguous (several readable matches) or not found.</summary>
internal readonly record struct ResolvedReference(Guid? Id, bool Ambiguous)
{
    public static readonly ResolvedReference NotFound = new(null, false);
}

/// <summary>
/// Resolves reference cells matched by display or import key, with exactly the caller's <c>/query</c>: the target's
/// <see cref="SqlCompiler.BuildRows"/> with the caller's permissions (tenant, read predicate, readable members only). First an exact
/// <c>in</c> per chunk of 100 distinct values; values still unmatched (text members only) go through a case-insensitive fallback
/// (<c>startsWith</c> per chunk of 20, filtered in memory by folded equality). An exact match wins over folded ones. A missing and an
/// unreadable target are the same "not found"; ambiguity counts readable rows only.
/// </summary>
internal sealed class ReferenceResolver(KeelRuntime runtime, EffectivePermissions permissions, CriteriaContext context)
{
    private const int ExactChunk = 100;
    private const int FoldChunk = 20;
    private const int Take = 1000;

    public async Task<Dictionary<string, ResolvedReference>> ResolveAsync(EntityDescriptor target, MemberDescriptor leaf,
        IReadOnlyCollection<string> texts, CancellationToken ct)
    {
        var result = new Dictionary<string, ResolvedReference>(StringComparer.Ordinal);
        var p = permissions.For(target);
        if (!p.CanRead || !p.CanReadMember(leaf.Index) || target.Key is not { } key)
        {
            foreach (var t in texts) result[t] = ResolvedReference.NotFound;
            return result;
        }
        // Exact: canonical text → the input texts that produce it.
        var byCanon = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in texts)
        {
            if (Canon(leaf.DataType, t) is { } c)
            {
                if (!byCanon.TryGetValue(c, out var list)) byCanon[c] = list = [];
                list.Add(t);
            }
            else result[t] = ResolvedReference.NotFound;
        }
        var hits = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        foreach (var chunk in byCanon.Keys.Chunk(ExactChunk))
        {
            var filter = Crit.In(leaf.Name, [.. chunk.Select(c => Operand(leaf.DataType, c))]);
            foreach (var (id, value) in await ReadAsync(target, key, leaf, filter, p, ct))
            {
                if (!hits.TryGetValue(value, out var ids)) hits[value] = ids = [];
                if (!ids.Contains(id)) ids.Add(id);
            }
        }
        var unmatched = new List<string>();
        foreach (var (canon, inputs) in byCanon)
        {
            if (hits.TryGetValue(canon, out var ids) && ids.Count > 0)
                foreach (var t in inputs) result[t] = ids.Count == 1 ? new(ids[0], false) : new(null, true);
            else if (leaf.DataType == DataType.String) unmatched.Add(canon);
            else foreach (var t in inputs) result[t] = ResolvedReference.NotFound;
        }
        // Case-insensitive fallback for text members.
        foreach (var chunk in unmatched.Chunk(FoldChunk))
        {
            var filter = Crit.Or([.. chunk.Select(v => Crit.StartsWith(leaf.Name, v))]);
            var rows = await ReadAsync(target, key, leaf, filter, p, ct);
            foreach (var v in chunk)
            {
                var folded = ImportValueConverter.Key(v);
                var ids = rows.Where(r => ImportValueConverter.Key(r.Value) == folded).Select(r => r.Id).Distinct().ToList();
                var outcome = ids.Count switch { 0 => ResolvedReference.NotFound, 1 => new ResolvedReference(ids[0], false), _ => new(null, true) };
                foreach (var t in byCanon[v]) result[t] = outcome;
            }
        }
        return result;
    }

    private async Task<List<(Guid Id, string Value)>> ReadAsync(EntityDescriptor target, MemberDescriptor key, MemberDescriptor leaf,
        CriteriaNode filter, EntityPermissions p, CancellationToken ct)
    {
        var request = new QueryRequest { Filter = filter, Select = [key.Name, leaf.Name], Take = Take };
        var spec = runtime.Postgres.Compiler.BuildRows(target, request, p, context);
        int keyColumn = -1, leafColumn = -1;
        for (var i = 0; i < spec.Columns.Count; i++)
        {
            if (spec.Columns[i] is not { Kind: SqlColumnKind.Member, Member: { } m }) continue;
            if (ReferenceEquals(m, key) && keyColumn < 0) keyColumn = i;
            else if (ReferenceEquals(m, leaf) && leafColumn < 0) leafColumn = i;
        }
        var rows = await runtime.Postgres.ReadRowsAsync(spec, context, ct);
        var result = new List<(Guid, string)>(rows.Count);
        foreach (var row in rows)
            if (!row[keyColumn].IsNull && !row[leafColumn].IsNull && Text(row[leafColumn]) is { } text) result.Add((row[keyColumn].AsGuid, text));
        return result;
    }

    /// <summary>The canonical text of a cell for <paramref name="type"/> (null: the text cannot be such a value).</summary>
    private static string? Canon(DataType type, string text) => type switch
    {
        DataType.String => text,
        DataType.Int32 or DataType.Int64 => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)
            ? l.ToString(CultureInfo.InvariantCulture) : null,
        DataType.Guid => Guid.TryParse(text, out var g) ? g.ToString("D") : null,
        _ => null,
    };

    private static Operand Operand(DataType type, string canon) => type switch
    {
        DataType.Int32 or DataType.Int64 => Keel.Criteria.Operand.Of(long.Parse(canon, CultureInfo.InvariantCulture)),
        _ => Keel.Criteria.Operand.Of(canon),
    };

    private static string? Text(TypedValue v) => v.Type switch
    {
        DataType.String => v.AsString,
        DataType.Int32 => v.AsInt32.ToString(CultureInfo.InvariantCulture),
        DataType.Int64 => v.AsInt64.ToString(CultureInfo.InvariantCulture),
        DataType.Guid => v.AsGuid.ToString("D"),
        _ => null,
    };
}
