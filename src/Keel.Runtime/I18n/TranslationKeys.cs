using Keel.Metadata;
using Keel.Runtime.Views;

namespace Keel.Runtime.I18n;

/// <summary>Startup check of translation keys against the model and the code views (unknown keys are logged, never fatal).</summary>
public static class TranslationKeys
{
    /// <summary>Every key the model and views can resolve (<c>msg:</c> keys are open-ended and not listed).</summary>
    public static HashSet<string> Known(ModelRegistry registry, ViewRegistry views)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in registry.Entities.Concat(registry.ParametersObjects))
        {
            keys.Add(TextSource.Keys.Entity(e.Id));
            if (e.NavigationGroup is { } group) keys.Add("nav:" + group);
            foreach (var m in e.Members)
            {
                keys.Add(TextSource.Keys.Member(m.Id));
                foreach (var v in m.EnumValues) keys.Add(TextSource.Keys.Enum(m.Id, v.Name));
            }
            foreach (var c in e.Calculated)
            {
                keys.Add(TextSource.Keys.Calculated(c.Id));
                foreach (var v in c.EnumValues) keys.Add(TextSource.Keys.Enum(c.Id, v.Name));
            }
            foreach (var c in e.Collections) keys.Add(TextSource.Keys.Collection(c.Id));
            foreach (var r in e.Rules) keys.Add(TextSource.Keys.Rule(r.Id));
            foreach (var u in e.UniqueKeys) keys.Add(TextSource.Keys.Unique(e.Id, u.Name));
            foreach (var t in e.TrendCharts) keys.Add(TextSource.Keys.Trend(e.Id, t.Name));
            foreach (var k in e.Kanbans) keys.Add(TextSource.Keys.Kanban(e.Id, k.Name));
            foreach (var a in e.Alarms)
            {
                keys.Add(TextSource.Keys.Alarm(a.Id));
                keys.Add(TextSource.Keys.Alarm(a.Id) + ".message");
            }
        }
        foreach (var a in registry.Actions.Concat(registry.AppActions))
        {
            keys.Add(TextSource.Keys.Action(a.Id));
            if (a.Confirmation is not null) keys.Add(TextSource.Keys.Action(a.Id) + ".confirmation");
            if (a.Category is { } category) keys.Add("category:" + category);
            foreach (var c in a.Choices) keys.Add("choice:" + a.Id + "." + c.Value);
        }
        foreach (var (id, view) in views.Views)
        {
            keys.Add(TextSource.Keys.View(id));
            foreach (var n in view.Root.Descendants()) keys.Add(TextSource.Keys.Layout(id, n.Id));
        }
        foreach (var d in views.Dashboards)
        {
            keys.Add(TextSource.Keys.Dashboard(d.Id));
            if (d.NavigationGroup is { } group) keys.Add("nav:" + group);
            foreach (var w in d.Widgets)
            {
                keys.Add(TextSource.Keys.DashboardWidget(d.Id, w.Id));
                if (w.Markdown is not null) keys.Add(TextSource.Keys.DashboardWidget(d.Id, w.Id) + ".text");
            }
        }
        foreach (var module in registry.Modules)
            foreach (var fluent in module.Views)
            {
                var builder = new Keel.Views.ViewsBuilder();
                fluent.Configure(builder);
                foreach (var set in builder.ObjectSets) keys.Add("objectSet:" + module.Name + "." + set.Name);
            }
        keys.Add("nav:" + "Default");
        return keys;
    }

    /// <summary>(locale, key) of every catalog key that the model does not know.</summary>
    public static List<(string Locale, string Key)> Unknown(TranslationCatalog catalog, ModelRegistry registry, ViewRegistry views)
    {
        var known = Known(registry, views);
        var unknown = new List<(string, string)>();
        foreach (var locale in catalog.Locales)
            foreach (var key in catalog.KeysOf(locale).Order(StringComparer.Ordinal))
                if (!key.StartsWith("msg:", StringComparison.Ordinal) && !known.Contains(key)) unknown.Add((locale, key));
        return unknown;
    }
}
