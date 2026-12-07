using System.Collections.Frozen;
using System.Text;
using Keel.Metadata;

namespace Keel.Runtime.I18n;

/// <summary>
/// The texts of one locale: looks a key up along the fallback chain (<c>tr-TR</c> → <c>tr</c> → the default locale) and falls back to
/// the descriptor literal. Ordinal only — no <c>CultureInfo</c> (hosts run with <c>InvariantGlobalization</c>); number and date
/// formatting is the client's job.
/// </summary>
public sealed class TextSource
{
    private readonly FrozenDictionary<string, string>[] _chain;

    internal TextSource(string locale, FrozenDictionary<string, string>[] chain)
    {
        Locale = locale;
        _chain = chain;
    }

    /// <summary>The resolved locale (one of <see cref="TranslationCatalog.Locales"/>).</summary>
    public string Locale { get; }

    /// <summary>A text source without translations (descriptor literals and English message templates).</summary>
    public static TextSource Invariant { get; } = new(TranslationCatalog.FallbackLocale, []);

    /// <summary>The translation of <paramref name="key"/> along the fallback chain; null when no locale has it.</summary>
    public string? Find(string key)
    {
        foreach (var d in _chain)
            if (d.TryGetValue(key, out var text)) return text;
        return null;
    }

    public string Entity(EntityDescriptor e) => Find(Keys.Entity(e.Id)) ?? e.Caption;
    public string Member(MemberDescriptor m) => Find(Keys.Member(m.Id)) ?? m.Caption;
    public string Calculated(CalculatedMemberDescriptor c) => Find(Keys.Calculated(c.Id)) ?? Find(Keys.Member(c.Id)) ?? c.Caption;
    public string Enum(string memberId, EnumValue v) => Find(Keys.Enum(memberId, v.Name)) ?? v.Caption;
    public string Collection(CollectionDescriptor c) => Find(Keys.Collection(c.Id)) ?? c.Caption;
    public string Action(ActionDescriptor a) => Find(Keys.Action(a.Id)) ?? a.Caption;
    public string? Confirmation(ActionDescriptor a) => a.Confirmation is null ? null : Find(Keys.Action(a.Id) + ".confirmation") ?? a.Confirmation;
    public string Choice(ActionDescriptor a, ActionChoice c) => Find("choice:" + a.Id + "." + c.Value) ?? c.Caption;
    public string Trend(EntityDescriptor e, TrendChartDescriptor c) => Find(Keys.Trend(e.Id, c.Name)) ?? c.Caption;
    /// <summary>Caption of a Kanban board: its translation, else the declared caption, else the grouping member's caption.</summary>
    public string Kanban(EntityDescriptor e, KanbanDescriptor k) => Find(Keys.Kanban(e.Id, k.Name)) ?? k.Caption ?? Member(e.Members[k.Member]);
    /// <summary>Caption of an alarm rule (<c>alarm:{RuleId}</c>).</summary>
    public string Alarm(AlarmRuleDescriptor rule) => Find(Keys.Alarm(rule.Id)) ?? rule.Caption;
    /// <summary>Message template of an alarm rule (<c>alarm:{RuleId}.message</c>), else the declared message, else the caption.</summary>
    public string AlarmMessage(AlarmRuleDescriptor rule) => Find(Keys.Alarm(rule.Id) + ".message") ?? rule.Message ?? Alarm(rule);
    public string Nav(string group) => Find("nav:" + group) ?? group;
    /// <summary>Caption of an action category (toolbar menu); the category name itself stays the stable key.</summary>
    public string Category(string category) => Find("category:" + category) ?? category;

    /// <summary>The member as named in messages: its translated caption, else its name (the English messages name members).</summary>
    public string MemberInMessage(MemberDescriptor m) => Find(Keys.Member(m.Id)) ?? m.Name;

    /// <summary><c>msg:{code}</c> formatted with <paramref name="args"/>, else <paramref name="defaultTemplate"/> formatted.</summary>
    public string Message(string code, string defaultTemplate, params ReadOnlySpan<(string Name, string Value)> args) =>
        Format(Find(Keys.Message(code)) ?? defaultTemplate, args);

    /// <summary>Replaces <c>{name}</c> placeholders (ordinal); unknown placeholders stay as they are. No ICU plurals.</summary>
    public static string Format(string template, ReadOnlySpan<(string Name, string Value)> args)
    {
        if (args.Length == 0 || template.IndexOf('{') < 0) return template;
        var sb = new StringBuilder(template.Length + 32);
        var i = 0;
        while (i < template.Length)
        {
            var open = template.IndexOf('{', i);
            if (open < 0) break;
            var close = template.IndexOf('}', open + 1);
            if (close < 0) break;
            sb.Append(template, i, open - i);
            var name = template.AsSpan(open + 1, close - open - 1);
            var replaced = false;
            foreach (var (n, v) in args)
            {
                if (!name.SequenceEqual(n)) continue;
                sb.Append(v);
                replaced = true;
                break;
            }
            if (!replaced) sb.Append(template, open, close - open + 1);
            i = close + 1;
        }
        sb.Append(template, i, template.Length - i);
        return sb.ToString();
    }

    /// <summary>Key builders of the scheme documented on <see cref="Keel.I18n.TranslationSet"/>.</summary>
    public static class Keys
    {
        public static string Entity(string entityId) => "entity:" + entityId;
        public static string Alarm(string ruleId) => "alarm:" + ruleId;
        public static string Member(string memberId) => "member:" + memberId;
        public static string Calculated(string id) => "calc:" + id;
        public static string Enum(string memberId, string value) => "enum:" + memberId + "." + value;
        public static string Collection(string collectionId) => "collection:" + collectionId;
        public static string Action(string actionId) => "action:" + actionId;
        public static string View(string viewId) => "view:" + viewId;
        public static string Layout(string viewId, string nodeId) => "layout:" + viewId + "/" + nodeId;
        public static string Rule(string ruleId) => "rule:" + ruleId;
        public static string Unique(string entityId, string keyName) => "unique:" + entityId + "." + keyName;
        public static string Trend(string entityId, string chartName) => "trend:" + entityId + "." + chartName;
        public static string Kanban(string entityId, string boardName) => "kanban:" + entityId + "." + boardName;
        public static string Message(string code) => "msg:" + code;
        /// <summary>Caption of a dashboard (<c>dashboard:{Module}.{Name}</c>); widgets: <c>dashboard:{id}/{widget}</c>, text <c>….text</c>.</summary>
        public static string Dashboard(string dashboardId) => "dashboard:" + dashboardId;
        public static string DashboardWidget(string dashboardId, string widgetId) => "dashboard:" + dashboardId + "/" + widgetId;
    }
}
