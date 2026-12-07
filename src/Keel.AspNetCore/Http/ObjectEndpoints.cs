using System.Text.Json;
using Keel.Criteria;
using Keel.Data.Postgres;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Data;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Single-object endpoints of <c>/api/data/{entityId}</c>. Writes go through a <see cref="KeelSession"/> — the same pipeline as server
/// actions: entity logic (OnCreated / OnSaving / OnDeleting), validation (400 <c>errors</c>), permission-checked SQL, one transaction.
/// <list type="bullet">
/// <item><c>GET {id}</c>: readable members, reference display paths, <c>$canWrite</c>/<c>$canDelete</c>, readable calculated members and
/// (entities with actions) <c>$actions</c>: ids of the actions the caller may run on this object now.</item>
/// <item><c>GET new</c>: the defaults of a new object (OnCreated applied, nothing stored).</item>
/// <item><c>POST</c>: body → new object (OnCreated defaults, then the body) → commit → 201 with the stored object.</item>
/// <item><c>PATCH {id}</c>: object loaded with the read and write predicates (else 404) and locked, body applied, commit.</item>
/// <item><c>DELETE {id}</c>: object loaded with the read and delete predicates (else 404), OnDeleting, commit → 204.</item>
/// </list>
/// GET, POST and PATCH return <c>$version</c> (+ <c>ETag</c>); PATCH and DELETE honor <c>If-Match</c> (409 <c>code: concurrency</c>).
/// GET also returns <c>$counts</c> (readable elements per collection); GET, POST and PATCH return <c>$files</c> (metadata of the attached
/// files of readable file members). POST / PATCH bodies may carry aggregated collections
/// (<see cref="CollectionEndpoints.ApplyAggregatedAsync"/>).
/// </summary>
internal static class ObjectEndpoints
{
    public static async Task GetAsync(KeelCall call)
    {
        if (Semantic.SemanticEndpoints.WantsJsonLd(call))
        {
            await Semantic.SemanticEndpoints.GetObjectAsync(call); // Accept: application/ld+json (Keel:Semantic)
            return;
        }
        var entity = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var permissions = call.Permissions.For(entity);
        var actions = call.Runtime.Registry.ActionsOf(entity.Id).ToList();
        var runnable = actions.Where(a => a.Selection != Keel.Selection.None && call.Permissions.CanExecute(a)).ToList();
        var flags = runnable.Where(ActionCriteria.Has).Select(ActionCriteria.Of).ToList();
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildGetForView(entity, id, permissions, call.Context, flags);
        var rows = await postgres.ReadRowsAsync(spec, call.Context, call.Aborted);
        if (rows.Count == 0) throw new KeelNotFoundException();
        var row = rows[0];
        var values = new TypedValue[entity.Members.Count];
        bool canWrite = false;
        long? version = null;
        var counts = new List<(string Name, long Count)>();
        var flagValues = new List<bool>();
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        for (var i = 0; i < spec.Columns.Count; i++)
        {
            var c = spec.Columns[i];
            if (c is { Kind: SqlColumnKind.Member, Member: { } m } && ReferenceEquals(m, entity.Members[m.Index])) values[m.Index] = row[i];
            if (c.Name == SqlCompiler.CanWriteColumn) canWrite = row[i].AsBoolean;
            if (c.Kind == SqlColumnKind.Capability && c.IsInternal) flagValues.Add(!row[i].IsNull && row[i].AsBoolean);
            if (c.Kind == SqlColumnKind.Version) version = row[i].AsInt64;
            if (c.Kind == SqlColumnKind.CollectionCount) counts.Add((c.Name, row[i].IsNull ? 0 : row[i].AsInt64));
            if (c.IsInternal) continue;
            w.WritePropertyName(c.Name);
            TypedValueJson.Write(w, row[i]);
        }
        ObjectJson.WriteCalculated(w, entity, permissions, values);
        await WriteFilesAsync(call, w, entity, id, permissions, values);
        WriteVersion(call, w, version);
        if (counts.Count > 0)
        {
            w.WriteStartObject("$counts");
            foreach (var (name, count) in counts) w.WriteNumber(name, count);
            w.WriteEndObject();
        }
        if (actions.Count > 0)
        {
            w.WriteStartArray("$actions");
            var flag = 0;
            foreach (var a in runnable)
            {
                var ok = !ActionCriteria.Has(a) || flagValues[flag++];
                if (ok && (a.RequiredOperation != Operations.Write || canWrite)) w.WriteStringValue(a.Id);
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>
    /// <c>"$files":{"PhotoId":{"fileName","contentType","size"}}</c> for readable file members with a value attached to this object (one
    /// extra statement, only for entities with file members).
    /// </summary>
    private static async Task WriteFilesAsync(KeelCall call, System.Text.Json.Utf8JsonWriter w, EntityDescriptor entity, Guid id,
        EntityPermissions permissions, TypedValue[] values)
    {
        var members = entity.Members.Where(m => m.File is not null && permissions.CanReadMember(m.Index) && !values[m.Index].IsNull
            && values[m.Index].Type == DataType.Guid).ToList();
        if (members.Count == 0) return;
        var files = await new Keel.Data.Postgres.Files.PgFileStore(call.Runtime.Postgres.DataSource)
            .ListAttachedAsync(call.Context, entity.Id, id, [.. members.Select(m => values[m.Index].AsGuid).Distinct()], call.Aborted);
        w.WriteStartObject("$files");
        foreach (var m in members)
        {
            if (files.Find(f => f.Id == values[m.Index].AsGuid && f.OwnerMember == m.Name) is not { } f) continue;
            w.WriteStartObject(m.Name);
            w.WriteString("fileName", f.FileName);
            w.WriteString("contentType", f.ContentType);
            w.WriteNumber("size", f.Size);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    public static async Task NewAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var permissions = call.Permissions.For(entity);
        if (!permissions.CanCreate) throw KeelForbiddenException.For(MessageCodes.ForbiddenCreate, entity);
        await using var session = call.OpenSession();
        var entry = session.Create(entity);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        foreach (var m in entity.Members)
        {
            if (m.IsKey || !(permissions.CanReadMember(m.Index) || permissions.CanCreateMember(m.Index))) continue;
            w.WritePropertyName(m.Name);
            var value = entry.BaselineValues[m.Index];
            if (MemberRules.IsUnset(m, value.ToObject())) w.WriteNullValue(); // e.g. a DateTime nobody set: empty, not 0001-01-01
            else TypedValueJson.Write(w, value);
        }
        ObjectJson.WriteCalculated(w, entity, permissions, entry.BaselineValues);
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task CreateAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var permissions = call.Permissions.For(entity);
        if (!permissions.CanCreate) throw KeelForbiddenException.For(MessageCodes.ForbiddenCreate, entity);
        using var body = await call.ReadBodyAsync();
        var values = EntityBodyReader.Read(body.WrittenSpan, entity, permissions, BodyMode.Create, applyDefaults: false, aggregated: true);
        await using var session = call.OpenSession();
        var entry = session.Create(entity, values.Key);
        session.Apply(entry, values.Values, values.Present);
        await CollectionEndpoints.ApplyAggregatedAsync(session, entry, values, call.Aborted);
        await session.CommitAsync(call.Aborted);
        call.Http.Response.Headers.Location = $"{call.Http.Request.PathBase}{call.Http.Request.Path}/{entry.Key:D}";
        await SendStoredAsync(call, entry, permissions, StatusCodes.Status201Created);
    }

    public static async Task PatchAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var permissions = call.Permissions.For(entity);
        using var body = await call.ReadBodyAsync();
        var values = EntityBodyReader.Read(body.WrittenSpan, entity, permissions, BodyMode.Update, aggregated: true);
        if (!values.Present.Any(p => p) && values.Collections.Count == 0) throw new KeelQueryException("No fields to update.");
        var expected = call.IfMatchVersion();
        await using var session = call.OpenSession();
        var entry = await session.LoadAsync(entity, id, Operations.Write, forUpdate: true, [], call.Aborted)
            ?? throw new KeelNotFoundException();
        if (expected is { } v) session.ExpectVersion(entry, v);
        session.Apply(entry, values.Values, values.Present);
        await CollectionEndpoints.ApplyAggregatedAsync(session, entry, values, call.Aborted);
        await session.CommitAsync(call.Aborted);
        await SendStoredAsync(call, entry, permissions, StatusCodes.Status200OK);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        if (!call.Permissions.For(entity).CanDelete) throw KeelForbiddenException.For(MessageCodes.ForbiddenDelete, entity);
        await using var session = call.OpenSession();
        var expected = call.IfMatchVersion();
        var entry = await session.LoadAsync(entity, id, Operations.Delete, forUpdate: true, [], call.Aborted)
            ?? throw new KeelNotFoundException();
        if (expected is { } v) session.ExpectVersion(entry, v);
        session.Delete(entry);
        await session.CommitAsync(call.Aborted);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static async Task SendStoredAsync(KeelCall call, SessionEntry entry, EntityPermissions permissions, int status)
    {
        await using var response = new JsonResponse();
        response.Writer.WriteStartObject();
        var values = entry.Stored ?? entry.BaselineValues;
        ObjectJson.WriteProperties(response.Writer, entry.Entity, permissions, values);
        await WriteFilesAsync(call, response.Writer, entry.Entity, entry.Key, permissions, [.. values]);
        WriteVersion(call, response.Writer, entry.Version);
        response.Writer.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, status);
    }

    /// <summary><c>"$version": "123"</c> (a string: clients echo it in <c>If-Match</c>) and the matching <c>ETag</c> header.</summary>
    private static void WriteVersion(KeelCall call, System.Text.Json.Utf8JsonWriter w, long? version)
    {
        if (version is not { } v) return;
        var text = v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        w.WriteString(SqlCompiler.VersionColumn, text);
        call.Http.Response.Headers.ETag = "\"" + text + "\"";
    }
}

/// <summary>Parsed TargetCriteria of actions (validated at compile time, parsed once).</summary>
internal static class ActionCriteria
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CriteriaNode> Cache = new(StringComparer.Ordinal);

    /// <summary>Does the action restrict its targets (TargetCriteria JSON or a pre-built node such as a transition's state and guard)?</summary>
    public static bool Has(ActionDescriptor action) => action.HasTargetCriteria;

    /// <summary>The target criteria: the pre-built node when present, else the parsed (cached) TargetCriteria JSON.</summary>
    public static CriteriaNode Of(ActionDescriptor action) => action.TargetCriteriaNode
        ?? Cache.GetOrAdd(action.Id, static (_, a) => CriteriaJson.Parse(a.TargetCriteria!), action);
}
