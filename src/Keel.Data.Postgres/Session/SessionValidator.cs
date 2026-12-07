using Keel.Criteria;
using Keel.Logic;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Data;
using Keel.Runtime.Evaluation;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Data.Postgres;

/// <summary>
/// Validation of a commit (after the logic rounds, before any write). Errors of the session's first object (the request's object)
/// are keyed by member name; errors of objects with an <see cref="SessionEntry.ErrorPath"/> (aggregated parts of the request) are
/// keyed <c>Lines[2].Member</c> / <c>Lines[2]</c>; errors of other objects are object-level (<c>""</c>), prefixed with their entity caption.
/// <list type="bullet">
/// <item>Annotations ([Required], [StringLength], [Range], decimal precision, non-nullable members) of every member that is written.</item>
/// <item>[Unique]: tenant-wide existence probe (and duplicates among the session's own objects); NULL never conflicts. The message never
/// contains the conflicting object or its values.</item>
/// <item>Reference data source criteria (<see cref="DataSourceValidator"/>).</item>
/// <item>[RuleCriteria]: evaluated in memory with SQL semantics (UNKNOWN fails); reference paths read the target as trusted code.</item>
/// <item>EntityLogic.Validate.</item>
/// </list>
/// </summary>
internal static class SessionValidator
{
    private static readonly Dictionary<string, CriteriaNode> ParsedRules = [];
    private static readonly Lock RulesLock = new();

    public static async ValueTask ValidateAsync(KeelSession session, List<KeelSession.Work> work, FileLinks? files,
        CancellationToken cancellationToken)
    {
        if (work.Count == 0) return;
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var codes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var text = session.Text;
        var primary = session.ErrorPrimary ?? (session.FirstObjectErrorsByMember && session.Entries.Count > 0 ? session.Entries[0] : null);
        foreach (var w in work)
        {
            string? prefix = null;
            void Add(string member, string message, string code)
            {
                if (w.Entry.ErrorPath is { } path)
                {
                    Put(member.Length == 0 ? path : path + "." + member, message, code);
                    return;
                }
                var own = ReferenceEquals(w.Entry, primary);
                var key = own ? member : "";
                if (!own) message = (prefix ??= Prefix(session, w)) + message;
                Put(key, message, code);
            }
            void Put(string key, string message, string code)
            {
                if (!errors.TryGetValue(key, out var list)) errors[key] = list = [];
                if (list.Contains(message)) return;
                list.Add(message);
                if (!codes.TryGetValue(key, out var codeList)) codes[key] = codeList = [];
                codeList.Add(code);
            }
            var entity = w.Entry.Entity;
            if (w.IsDelete)
            {
                await RulesAsync(session, w, RuleContext.Delete, Add, cancellationToken);
                continue;
            }
            foreach (var m in entity.Members)
                if (w.Write[m.Index] && MemberRules.Violation(m, w.Values[m.Index].ToObject(), w.IsNew) is { } violation)
                    Add(m.Name, MemberRules.Format(violation, m, text), violation.Code);
            if (files is not null)
                foreach (var m in files.Invalid(w))
                    Add(m.Name, text.Message(MessageCodes.FileInvalid, MessageCodes.Template(MessageCodes.FileInvalid)), MessageCodes.FileInvalid);
            await UniqueAsync(session, w, work, Add, cancellationToken);
            await DataSourceValidator.ValidateAsync(session, w, work, Add, cancellationToken);
            await RulesAsync(session, w, RuleContext.Save, Add, cancellationToken);
            var logic = session.Executor.Compiler.Registry.LogicOf(entity.Id);
            if (logic.Count > 0)
            {
                var context = new ValidateContext(session, session.Services, w.IsNew, w.Changed, cancellationToken);
                foreach (var l in logic) l.Validate(w.Entry.Object, context);
                foreach (var (member, message) in context.Errors) Add(member, message, MessageCodes.Logic);
            }
        }
        if (errors.Count > 0)
            throw new KeelValidationException(errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal),
                codes.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal),
                text.Message(MessageCodes.ValidationFailed, MessageCodes.Template(MessageCodes.ValidationFailed)));
    }

    /// <summary>"Product 'Drill': " — the display member only when the caller may read it (sessions hold full objects).</summary>
    private static string Prefix(KeelSession session, KeelSession.Work w)
    {
        var entity = w.Entry.Entity;
        var display = entity.Display;
        if (display.IsKey || !session.Permissions.For(entity).CanReadMember(display.Index)
            || w.Values[display.Index].ToObject() is not string { Length: > 0 } text)
            return session.Text.Entity(entity) + ": ";
        return $"{session.Text.Entity(entity)} '{(text.Length > 80 ? text[..80] + "…" : text)}': ";
    }

    private static async ValueTask UniqueAsync(KeelSession session, KeelSession.Work w, List<KeelSession.Work> work,
        Action<string, string, string> add, CancellationToken cancellationToken)
    {
        var entity = w.Entry.Entity;
        var text = session.Text;
        foreach (var key in entity.UniqueKeys)
        {
            var members = key.Members.Select(n => entity.FindMember(n)!).ToList();
            if (!w.IsNew && !members.Exists(m => w.Write[m.Index])) continue;
            if (members.Exists(m => w.Values[m.Index].IsNull)) continue;
            var duplicate = work.Exists(o => !ReferenceEquals(o, w) && !o.IsDelete && ReferenceEquals(o.Entry.Entity, entity)
                && members.TrueForAll(m => o.Values[m.Index].Equals(w.Values[m.Index])));
            if (!duplicate)
            {
                var probe = session.Executor.Compiler.BuildUniqueProbe(entity,
                    [.. members.Select(m => (m, w.Values[m.Index]))], w.Entry.Key, session.Context);
                var rows = await session.ReadAsync(probe, cancellationToken);
                duplicate = rows.Count > 0 && rows[0][0].AsBoolean;
            }
            if (!duplicate) continue;
            var message = text.Find(TextSource.Keys.Unique(entity.Id, key.Name)) ?? key.Message ?? (members.Count == 1
                ? text.Message(MessageCodes.Unique, MessageCodes.Template(MessageCodes.Unique), ("member", text.Member(members[0])))
                : text.Message(MessageCodes.UniqueCombination, MessageCodes.Template(MessageCodes.UniqueCombination),
                    ("members", string.Join(", ", members.Select(text.Member)))));
            // Composite keys: object-level, except for aggregated parts (ErrorPath), where the last member of the key gets the error
            // so the inline grid shows it on a cell (e.g. Lines[2].ProductId for OrderId + ProductId).
            add(members.Count == 1 ? members[0].Name : w.Entry.ErrorPath is not null ? members[^1].Name : "", message,
                members.Count == 1 ? MessageCodes.Unique : MessageCodes.UniqueCombination);
        }
    }

    private static async ValueTask RulesAsync(KeelSession session, KeelSession.Work w, RuleContext context, Action<string, string, string> add,
        CancellationToken cancellationToken)
    {
        var entity = w.Entry.Entity;
        var rules = entity.Rules.Where(r => r.Context == context).ToList();
        if (rules.Count == 0) return;
        var row = w.Values.Select(v => v.ToObject()).ToArray();
        var references = new Dictionary<string, object?>(StringComparer.Ordinal);
        var resolver = session.Executor.Compiler.Resolver;
        foreach (var rule in rules)
        {
            var criteria = Parse(rule);
            foreach (var path in CriteriaWalker.Fields(criteria))
            {
                var field = resolver.Resolve(entity, path, null, FieldUsage.Filter);
                if (!field.IsReference || references.ContainsKey(field.Path)) continue;
                references[field.Path] = row[field.Root.Index] is Guid key ? await session.ReadReferenceAsync(field, key, cancellationToken) : null;
            }
            var evaluator = new CriteriaEvaluator(session.Executor.Compiler.Registry, session.Context, (f, _) => references.GetValueOrDefault(f.Path));
            if (!evaluator.Matches(entity, criteria, row))
                add(rule.Member ?? "", session.Text.Find(TextSource.Keys.Rule(rule.Id)) ?? rule.Message, MessageCodes.Rule);
        }
    }

    /// <summary>Rules were checked at compile time; parsed once per rule id.</summary>
    private static CriteriaNode Parse(RuleDescriptor rule)
    {
        lock (RulesLock)
        {
            if (!ParsedRules.TryGetValue(rule.Id, out var node)) ParsedRules[rule.Id] = node = CriteriaJson.Parse(rule.Criteria);
            return node;
        }
    }
}
