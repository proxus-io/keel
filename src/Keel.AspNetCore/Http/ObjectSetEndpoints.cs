using Keel.Criteria;
using Keel.Data.Postgres.ObjectSets;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.ObjectSets;
using Keel.Runtime.Query;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Named object sets (<see cref="ObjectSetDefinition"/>), shared by the UI, MCP and the natural-language filter:
/// <list type="bullet">
/// <item><c>GET /api/object-sets?entity=</c>: the sets the caller may see AND evaluate (code sets, the tenant's shared sets, the caller's
/// personal sets), optionally only those yielding objects of <c>entity</c>; <c>GET /api/object-sets/{name}</c>: one of them (else 404).</item>
/// <item><c>POST /api/object-sets</c> (201), <c>PUT|DELETE /api/object-sets/{id}</c> (<c>If-Match</c> version ⇒ 409 when stale): personal
/// sets by their owner; shared sets (<c>"scope":"tenant"</c>) only with the organization-settings capability (else 403
/// <c>keel.forbidden.objectSets</c>). Criteria, traversal and sort are validated with the caller's permissions; name, entity and scope never
/// change. Audited as <c>Keel.ObjectSet</c>. Not under view-as.</item>
/// <item><c>POST /api/object-sets/{name}/rows</c> (a list query body: select, sort, take, after, filter, groupBy, aggregates, ANDed with
/// the set) and <c>GET /api/object-sets/{name}/count</c> <c>{"count":n}</c>: the list query path with <c>{"inSet":name}</c>.</item>
/// </list>
/// Every evaluation runs with the CALLER's permissions (<see cref="ObjectSetResolver"/>): a shared set yields fewer rows to a weaker
/// caller; a set the caller cannot see or evaluate is 404 here and the uniform unknown-set 400 inside a filter.
/// </summary>
internal static class ObjectSetEndpoints
{
    public static void Map(Microsoft.AspNetCore.Routing.RouteGroupBuilder api)
    {
        api.MapGet("/object-sets", KeelHandler.Wrap("objectSets", ListAsync));
        api.MapPost("/object-sets", KeelHandler.Wrap("objectSet.create", CreateAsync));
        api.MapGet("/object-sets/{name}", KeelHandler.Wrap("objectSet.get", GetAsync));
        api.MapPut("/object-sets/{id}", KeelHandler.Wrap("objectSet.update", UpdateAsync));
        api.MapDelete("/object-sets/{id}", KeelHandler.Wrap("objectSet.delete", DeleteAsync));
        api.MapPost("/object-sets/{name}/rows", KeelHandler.Wrap("objectSet.rows", RowsAsync));
        api.MapGet("/object-sets/{name}/count", KeelHandler.Wrap("objectSet.count", CountAsync));
    }

    public static async Task ListAsync(KeelCall call)
    {
        string? entityFilter = call.Http.Request.Query["entity"] is { Count: 1 } e ? e.ToString() : null;
        var visible = await VisibleAsync(call);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("sets");
        foreach (var set in visible)
            if (entityFilter is null || set.Target.Id == entityFilter) ObjectSetWriter.Write(w, call, set);
        w.WriteEndArray();
        w.WriteBoolean("canShare", CanShare(call));
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task GetAsync(KeelCall call)
    {
        var set = await NamedAsync(call);
        await using var response = new JsonResponse();
        ObjectSetWriter.Write(response.Writer, call, set);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task RowsAsync(KeelCall call)
    {
        var name = RouteName(call);
        QueryRequest body;
        using (var buffer = await call.ReadBodyAsync()) body = QueryRequestJson.Parse(buffer.WrittenSpan);
        call.UseAnchorZone(body.TimeZone);
        call.UseZoneMode(body.ZoneMode, body.TimeZone is not null);
        var set = await NamedAsync(call, name);
        CriteriaNode filter = body.Filter is null ? new InSetNode(name) : new GroupNode(GroupOperator.And, [new InSetNode(name), body.Filter]);
        await call.UseObjectSetsAsync(filter);
        var request = new QueryRequest
        {
            Filter = filter,
            Sort = body.Sort.Count > 0 || body.GroupBy is not null || body.Aggregates.Count > 0 ? body.Sort : set.Definition.Sort,
            Select = body.Select,
            GroupBy = body.GroupBy,
            Aggregates = body.Aggregates,
            Take = body.Take,
            After = body.After,
        };
        await using var response = new JsonResponse();
        await call.Runtime.Postgres.QueryAsync(set.Target, request, call.Permissions.For(set.Target), call.Context, response.Writer, call.Aborted);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task CountAsync(KeelCall call)
    {
        var set = await NamedAsync(call);
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildGroups(set.Target, new QueryRequest { Filter = new InSetNode(set.Definition.Name) },
            call.Permissions.For(set.Target), call.Context);
        var rows = await postgres.ReadRowsAsync(spec, call.Context, call.Aborted);
        await using var response = new JsonResponse();
        response.Writer.WriteStartObject();
        response.Writer.WriteNumber("count", rows.Count == 0 ? 0 : rows[0][0].AsInt64);
        response.Writer.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task CreateAsync(KeelCall call)
    {
        var input = await ReadAsync(call);
        var kind = input.Scope ?? ObjectSetKind.User;
        if (kind == ObjectSetKind.Tenant) RequireShare(call);
        if (ObjectSetRules.NameError(input.Name) is { } nameError) throw new KeelValidationException("name", nameError);
        var name = input.Name!;
        if (call.Runtime.ObjectSets.Find(name) is not null) throw PgObjectSetStore.Duplicate();
        var definition = await ValidateAsync(call, input, name, kind, input.Entity);
        var limit = kind == ObjectSetKind.Tenant ? ObjectSetRules.MaxTenantSets : ObjectSetRules.MaxPersonalSets;
        if (await call.ObjectSetStore.CountAsync(call.ObjectSetContext, kind, call.Aborted) >= limit)
            throw new KeelQueryException($"At most {limit} {(kind == ObjectSetKind.Tenant ? "shared" : "personal")} object sets.");
        (Guid Id, long Version) created;
        await using (var session = call.OpenSession())
        {
            created = await PgObjectSetStore.CreateAsync(session, Write(definition, input), call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        call.Http.Response.Headers.Location = $"{call.Http.Request.PathBase}{call.Http.Request.Path}/{Uri.EscapeDataString(name)}";
        await SendVersionAsync(call, created.Version, StatusCodes.Status201Created, created.Id, name);
    }

    public static async Task UpdateAsync(KeelCall call)
    {
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        var current = await call.ObjectSetStore.GetAsync(call.ObjectSetContext, call.Runtime.Registry, id, call.Aborted) ?? throw new KeelNotFoundException();
        RequireEdit(call, current);
        var input = await ReadAsync(call);
        if (input.Name is not null && input.Name != current.Name) throw new KeelValidationException("name", "The name of an object set cannot be changed.");
        if (input.Scope is { } scope && scope != current.Kind) throw new KeelValidationException("scope", "The scope of an object set cannot be changed.");
        if (input.Entity is not null && input.Entity != current.EntityId) throw new KeelValidationException("entity", "The entity of an object set cannot be changed.");
        var definition = await ValidateAsync(call, input, current.Name, current.Kind, current.EntityId);
        long version;
        await using (var session = call.OpenSession())
        {
            version = await PgObjectSetStore.UpdateAsync(session, call.Runtime.Registry, id, Write(definition, input), expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        await SendVersionAsync(call, version, StatusCodes.Status200OK, id, current.Name);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        var current = await call.ObjectSetStore.GetAsync(call.ObjectSetContext, call.Runtime.Registry, id, call.Aborted) ?? throw new KeelNotFoundException();
        RequireEdit(call, current);
        await using (var session = call.OpenSession())
        {
            await PgObjectSetStore.DeleteAsync(session, call.Runtime.Registry, id, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>Every set the caller may see and evaluate (code, shared, personal), resolved with the caller's permissions, by name.</summary>
    internal static async Task<List<ResolvedObjectSet>> VisibleAsync(KeelCall call)
    {
        var stored = await call.ObjectSetStore.ListAsync(call.ObjectSetContext, call.Runtime.Registry, call.Aborted);
        var all = new List<ObjectSetDefinition>([.. call.Runtime.ObjectSets.Sets, .. stored]);
        ObjectSetLoader loader = (names, _) => new([.. all.Where(d => names.Contains(d.Name))]);
        var resolver = new FieldResolver(call.Runtime.Registry);
        var result = new List<ResolvedObjectSet>();
        foreach (var definition in all.OrderBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.Kind))
        {
            try
            {
                result.Add(await ObjectSetResolver.ResolveAsync(definition, loader, resolver, call.Permissions, call.Context, call.Aborted));
            }
            catch (KeelQueryException)
            {
                // Not evaluable for this caller (unreadable entity, member or relation): not listed.
            }
        }
        return result;
    }

    /// <summary>The set named by the route (precedence personal → shared → code), resolved for the caller; 404 when it cannot be.</summary>
    private static async Task<ResolvedObjectSet> NamedAsync(KeelCall call, string? name = null)
    {
        name ??= RouteName(call);
        try
        {
            await call.UseObjectSetsAsync(new InSetNode(name));
        }
        catch (KeelQueryException)
        {
            throw NotFound();
        }
        return call.Context.Sets?.Sets.GetValueOrDefault(name) ?? throw NotFound();
    }

    private static string RouteName(KeelCall call) =>
        call.Http.Request.RouteValues["name"] is string s && ObjectSetRules.NameError(s) is null ? s : throw NotFound();

    private static KeelNotFoundException NotFound() => new("Unknown or inaccessible object set.");

    internal static bool CanShare(KeelCall call) => call.ViewAs is null && call.Permissions.CanEditTenantSettings;

    internal static bool CanEdit(KeelCall call, ObjectSetDefinition d) => call.ViewAs is null && d.Kind switch
    {
        ObjectSetKind.Tenant => call.Permissions.CanEditTenantSettings,
        ObjectSetKind.User => d.OwnerId == call.User.UserId,
        _ => false,
    };

    private static void RequireShare(KeelCall call)
    {
        if (!call.Permissions.CanEditTenantSettings)
            throw new KeelForbiddenException(MessageCodes.Template(MessageCodes.ForbiddenObjectSets)) { Code = MessageCodes.ForbiddenObjectSets };
    }

    private static void RequireEdit(KeelCall call, ObjectSetDefinition current)
    {
        if (current.Kind == ObjectSetKind.Tenant) RequireShare(call);
        else if (current.OwnerId != call.User.UserId) throw new KeelNotFoundException();
    }

    private static async Task<ObjectSetInput> ReadAsync(KeelCall call)
    {
        using var body = await RequestBody.ReadJsonAsync(call.Http, ObjectSetRules.MaxDefinitionBytes + 4096);
        return ObjectSetJson.ParseRequest(body.WrittenSpan);
    }

    /// <summary>Model and permission checks of a create / update (the caller's own input: real reasons, about what the caller may see).</summary>
    private static async Task<ObjectSetDefinition> ValidateAsync(KeelCall call, ObjectSetInput input, string name, ObjectSetKind kind, string? entityId)
    {
        var registry = call.Runtime.Registry;
        if (ObjectSetRules.CaptionError(input.Caption) is { } captionError) throw new KeelValidationException("caption", captionError);
        if (entityId is null || registry.Find(entityId) is not { Kind: EntityKind.Entity } entity || !call.Permissions.For(entity).CanRead)
            throw new KeelValidationException("entity", "Unknown or inaccessible entity.");
        if (ObjectSetRules.Target(registry, entity, input.Traverse) is not { } target)
            throw new KeelValidationException("traverse", "Unknown or inaccessible relation, or the wrong direction.");
        var definition = new ObjectSetDefinition
        {
            Name = name,
            Kind = kind,
            EntityId = entity.Id,
            TargetEntityId = target.Id,
            Criteria = input.Criteria,
            Traverse = input.Traverse,
            Sort = input.Sort,
            Caption = input.Caption!.Trim(),
            Captions = input.Captions,
            OwnerId = call.User.UserId,
        };
        var resolver = new FieldResolver(registry);
        await ObjectSetResolver.ResolveAsync(definition, call.ObjectSetLoader, resolver, call.Permissions, call.Context, call.Aborted, explain: true);
        foreach (var s in input.Sort) resolver.Resolve(target, s.Field, call.Permissions.For(target), FieldUsage.Sort);
        return definition;
    }

    private static ObjectSetWrite Write(ObjectSetDefinition d, ObjectSetInput input) =>
        new(d.Name, d.Kind, d.EntityId, d.Caption, ObjectSetJson.DefinitionJson(input.Criteria, input.Traverse, input.Sort, input.Captions));

    private static async Task SendVersionAsync(KeelCall call, long version, int status, Guid id, string name)
    {
        await using var response = new JsonResponse();
        response.Writer.WriteStartObject();
        response.Writer.WriteString("id", id);
        response.Writer.WriteString("name", name);
        response.Writer.WriteNumber("version", version);
        response.Writer.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, status);
    }
}

/// <summary>One set as JSON: <c>{"id","name","caption","captions","entity","targetEntity","scope","ownerId","ownerName","mine","canEdit",
/// "criteria","traverse","sort","createdAt","updatedAt","version"}</c> (captions of entities in the caller's locale).</summary>
internal static class ObjectSetWriter
{
    /// <summary>The caption in the locale of <paramref name="text"/>: code sets through the catalog (<c>objectSet:{name}</c>), stored sets by their captions.</summary>
    public static string Caption(TextSource text, ObjectSetDefinition d) =>
        d.Kind == ObjectSetKind.Code ? text.Find("objectSet:" + d.Name) ?? d.Caption : d.CaptionFor(text.Locale);

    /// <summary>One set per name (personal over shared over code: what an <c>inSet</c> of the caller means), in name order.</summary>
    public static List<ResolvedObjectSet> Effective(IEnumerable<ResolvedObjectSet> sets) =>
        [.. sets.GroupBy(s => s.Definition.Name, StringComparer.Ordinal).Select(g => g.MaxBy(s => s.Definition.Kind)!)];

    public static void Write(System.Text.Json.Utf8JsonWriter w, KeelCall call, ResolvedObjectSet set)
    {
        var d = set.Definition;
        w.WriteStartObject();
        if (d.Id is { } id) w.WriteString("id", id); else w.WriteNull("id");
        w.WriteString("name", d.Name);
        w.WriteString("caption", Caption(call.Text, d));
        w.WriteStartObject("captions");
        foreach (var (locale, text) in d.Captions.OrderBy(c => c.Key, StringComparer.Ordinal)) w.WriteString(locale, text);
        w.WriteEndObject();
        w.WriteString("defaultCaption", d.Caption);
        w.WriteString("entity", d.EntityId);
        w.WriteString("targetEntity", set.Target.Id);
        w.WriteString("targetCaption", call.Text.Entity(set.Target));
        w.WriteString("scope", ObjectSetDefinition.KindName(d.Kind));
        if (d.OwnerId is { } owner && d.Kind != ObjectSetKind.Code) w.WriteString("ownerId", owner); else w.WriteNull("ownerId");
        if (d.OwnerName is { } ownerName) w.WriteString("ownerName", ownerName); else w.WriteNull("ownerName");
        w.WriteBoolean("mine", d.Kind == ObjectSetKind.User || (d.Kind == ObjectSetKind.Tenant && d.OwnerId == call.User.UserId));
        w.WriteBoolean("canEdit", ObjectSetEndpoints.CanEdit(call, d));
        ObjectSetJson.WriteBody(w, d.Criteria, d.Traverse, d.Sort);
        if (d.CreatedAt is { } created) w.WriteString("createdAt", created); else w.WriteNull("createdAt");
        if (d.UpdatedAt is { } updated) w.WriteString("updatedAt", updated); else w.WriteNull("updatedAt");
        w.WriteNumber("version", d.Version);
        w.WriteEndObject();
    }
}
