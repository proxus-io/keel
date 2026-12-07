using System.Globalization;
using Keel.AspNetCore.Http;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Dashboards;
using Keel.Runtime.I18n;
using Keel.Runtime.Views;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Dashboards;

/// <summary>History (versions, restore) and copies (duplicate, editable copy of a code dashboard).</summary>
internal static partial class DashboardEndpoints
{
    /// <summary><c>{"items":[{"version","updatedAt","updatedBy","message"}]}</c>, newest first.</summary>
    public static async Task VersionsAsync(KeelCall call)
    {
        RequireActive(call);
        var row = await LoadAsync(call);
        var versions = await call.Runtime.DashboardStore.VersionsAsync(DashboardAccess.Reader(call), row.Id, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var v in versions)
        {
            w.WriteStartObject();
            w.WriteNumber("version", v.Version);
            w.WriteString("updatedAt", v.CreatedAt);
            w.WriteString("updatedBy", v.CreatedByName);
            if (v.Message is { } message) w.WriteString("message", message); else w.WriteNull("message");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>One version as a (read-only) <c>DashboardRecord</c>.</summary>
    public static async Task VersionAsync(KeelCall call)
    {
        RequireActive(call);
        var row = await LoadAsync(call);
        var version = await LoadVersionAsync(call, row.Id);
        var doc = DashboardAccess.Document(version.DocJson!);
        var asOf = row with { Version = version.Version, UpdatedAt = version.CreatedAt, UpdatedByName = version.CreatedByName, TitleJson = null, Title = doc.Title.Resolve(call.Locale) };
        await DashboardAccess.SendRecordAsync(call, asOf, doc, StatusCodes.Status200OK);
    }

    /// <summary>A new version whose document is a copy of version <c>{version}</c> (sharing unchanged). <c>If-Match</c> = the current version.</summary>
    public static async Task RestoreAsync(KeelCall call)
    {
        RequireWritable(call);
        var expected = call.IfMatchVersion();
        var current = await LoadAsync(call);
        if (!DashboardAccess.CanEdit(call, current)) throw DashboardAccess.Forbidden("You may not edit this dashboard.");
        var version = await LoadVersionAsync(call, current.Id);
        var doc = DashboardAccess.Document(version.DocJson!);
        DashboardRules.Check(doc);
        var message = "Restored version " + version.Version.ToString(CultureInfo.InvariantCulture);
        await WriteAsync(call, current.Id, expected, Write(doc, DashboardAccess.Sharing(current), message));
        await SendCurrentAsync(call, current.Id, StatusCodes.Status200OK);
    }

    /// <summary>A personal copy of a visible dashboard (body <c>{"title"?}</c>) without the widgets and variables the caller cannot read.</summary>
    public static async Task DuplicateAsync(KeelCall call)
    {
        RequireWritable(call);
        var source = await LoadAsync(call);
        var title = await OptionalTitleAsync(call);
        var doc = DashboardAccess.Document(source.DocJson!);
        var hidden = await DashboardAccess.HiddenAsync(call, doc);
        var registry = call.Runtime.Registry;
        bool Readable(string entity) => registry.Find(entity) is { } e && call.Permissions.For(e).CanRead;
        doc = doc with
        {
            Title = title is null ? doc.Title : LocalText.Of(title),
            Elements = [.. doc.Elements.Where(e => !hidden.Contains(e.Key))],
            Sections = [.. doc.Sections.Select(s => s with { Items = [.. s.Items.Where(i => !hidden.Contains(i.Element))] })],
            Variables = doc.Variables is null ? null : [.. doc.Variables.Where(v => v is not ObjectVariable o || Readable(o.Entity))],
            ContextEntity = doc.ContextEntity is { } context && Readable(context) ? context : null,
        };
        await ValidateAsync(call, doc, null);
        await CheckLimitAsync(call, shared: false);
        var id = await WriteAsync(call, null, null, Write(doc, DashboardSharing.Personal, null));
        await SendCreatedAsync(call, id);
    }

    /// <summary>A personal, editable v1 copy of the code dashboard <c>{code}</c> (<c>Module.Name</c>) with the widgets the caller may see.</summary>
    public static async Task FromCodeAsync(KeelCall call)
    {
        RequireWritable(call);
        var code = call.Http.Request.RouteValues["code"] as string;
        var definition = call.Runtime.Views.Dashboards.FirstOrDefault(d => d.Id == code) ?? throw new KeelNotFoundException("Unknown or inaccessible dashboard.");
        var widgets = DashboardRegistry.Visible(call.Runtime.Registry, definition, call.Permissions, call.Context);
        if (widgets.Count == 0) throw new KeelNotFoundException("Unknown or inaccessible dashboard.");
        var text = call.Text;
        var doc = DashboardFromCode.Convert(call.Runtime.Registry, definition, widgets,
            text.Find(TextSource.Keys.Dashboard(definition.Id)) ?? definition.Caption,
            w => text.Find(TextSource.Keys.DashboardWidget(definition.Id, w.Id)) ?? w.Caption ?? Keel.Views.ViewIds.Words(w.Id),
            w => text.Find(TextSource.Keys.DashboardWidget(definition.Id, w.Id) + ".text") ?? w.Markdown ?? "");
        // Whatever the converted queries cannot express for this caller is left out rather than failing the copy.
        var hidden = await DashboardAccess.HiddenAsync(call, doc);
        if (hidden.Count > 0)
            doc = doc with
            {
                Elements = [.. doc.Elements.Where(e => !hidden.Contains(e.Key))],
                Sections = [.. doc.Sections.Select(s => s with { Items = [.. s.Items.Where(i => !hidden.Contains(i.Element))] })],
            };
        await ValidateAsync(call, doc, null);
        await CheckLimitAsync(call, shared: false);
        var id = await WriteAsync(call, null, null, Write(doc, DashboardSharing.Personal, null));
        await SendCreatedAsync(call, id);
    }

    private static async Task<Data.Postgres.Dashboards.DashboardVersionRow> LoadVersionAsync(KeelCall call, Guid id)
    {
        var text = call.Http.Request.RouteValues["version"] as string;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) throw new KeelNotFoundException();
        return await call.Runtime.DashboardStore.VersionAsync(DashboardAccess.Reader(call), id, number, call.Aborted) ?? throw new KeelNotFoundException();
    }

    /// <summary>The optional <c>{"title"}</c> body of a duplicate (no body = keep the title).</summary>
    private static async Task<string?> OptionalTitleAsync(KeelCall call)
    {
        if (call.Http.Request.ContentLength is null or 0 && call.Http.Request.ContentType is null) return null;
        var request = await ReadAsync(call);
        if (request.Doc is not null || request.Sharing is not null || request.Message is not null)
            throw new KeelValidationException("$", "A duplicate takes only a 'title'.");
        if (request.Title is { } title && (title.Length is 0 or > DashboardRules.MaxTitle))
            throw new KeelValidationException("title", $"A title has 1 to {DashboardRules.MaxTitle} characters.");
        return request.Title;
    }
}
