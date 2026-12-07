using System.Text.Json;
using Keel.Data.Postgres;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Data;
using Keel.Runtime.Json;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Collections of <c>/api/data/{entityId}/{id}/collections/{name}</c>:
/// <list type="bullet">
/// <item><c>POST .../query</c>: the normal <see cref="Keel.Query.QueryRequest"/> (rows with keyset paging, or groups) over the readable
/// elements of the owner's collection. Owner missing/unreadable, unknown collection or unreadable element entity ⇒ 404.</item>
/// <item><c>POST .../link</c> / <c>.../unlink</c> (many-to-many): <c>{"ids":[..]}</c> ⇒ <c>{"affected":n}</c>. Write on the owner (404
/// otherwise, <c>If-Match</c> honored), every target readable (missing, foreign and unreadable ids all ⇒ the same 400).</item>
/// </list>
/// </summary>
internal static class CollectionEndpoints
{
    public static async Task QueryAsync(KeelCall call)
    {
        var owner = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var postgres = call.Runtime.Postgres;
        var (collection, element) = postgres.Compiler.ResolveCollection(owner, CollectionName(call), call.Permissions);
        var check = postgres.Compiler.BuildReadableCheck(owner, id, call.Permissions.For(owner), call.Context);
        var rows = await postgres.ReadRowsAsync(check, call.Context, call.Aborted);
        if (rows.Count == 0 || !rows[0][0].AsBoolean) throw new KeelNotFoundException();

        using var body = await call.ReadBodyAsync();
        var request = QueryRequestJson.Parse(body.WrittenSpan);
        call.UseAnchorZone(request.TimeZone);
        call.UseZoneMode(request.ZoneMode, request.TimeZone is not null);
        await call.UseObjectSetsAsync(request.Filter);
        await using var response = new JsonResponse();
        await postgres.QueryAsync(element, request, call.Permissions.For(element), call.Context, response.Writer, call.Aborted,
            new CollectionScope(collection, id));
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static Task LinkAsync(KeelCall call) => ChangeLinksAsync(call, link: true);

    public static Task UnlinkAsync(KeelCall call) => ChangeLinksAsync(call, link: false);

    private static async Task ChangeLinksAsync(KeelCall call, bool link)
    {
        var owner = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var (collection, _) = call.Runtime.Postgres.Compiler.ResolveCollection(owner, CollectionName(call), call.Permissions);
        if (!collection.IsManyToMany) throw new KeelQueryException($"'{collection.Caption}' is not a many-to-many collection: links apply to many-to-many collections only.");
        using var body = await call.ReadBodyAsync();
        var ids = ParseIds(body.WrittenSpan);
        var expected = call.IfMatchVersion();
        await using var session = call.OpenSession();
        var entry = await session.LoadAsync(owner, id, Operations.Write, forUpdate: true, [], call.Aborted) ?? throw new KeelNotFoundException();
        if (expected is { } v) session.ExpectVersion(entry, v);
        var affected = await session.LinkAsync(entry, collection.Name, ids, link, call.Aborted);
        await session.CommitAsync(call.Aborted);
        await using var response = new JsonResponse();
        response.Writer.WriteStartObject();
        response.Writer.WriteNumber("affected", affected);
        response.Writer.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>
    /// Applies the aggregated collections of a parent body to the session (after the parent itself, so the parent stays the session's
    /// first object): new elements are created with the inverse reference set to the parent; changed and deleted elements are loaded with
    /// the caller's write / delete predicates and must belong to this parent — otherwise 404 (missing, foreign, unreadable and
    /// unwritable look the same). Element permissions apply as for direct requests; nothing is inherited from the parent. Validation
    /// errors of an element are keyed by its path (<c>Lines[2].Quantity</c>).
    /// </summary>
    public static async ValueTask ApplyAggregatedAsync(KeelSession session, SessionEntry owner, EntityBody body, CancellationToken cancellationToken)
    {
        foreach (var c in body.Collections)
        {
            var inverse = c.Element.FindMember(c.Collection.InverseMember!)!;
            foreach (var item in c.Items)
            {
                var path = item.Path(c.Collection);
                SessionEntry entry;
                if (item.Id is not { } key)
                {
                    entry = session.Create(c.Element);
                    session.Apply(entry, item.Body!.Values, item.Body.Present);
                }
                else
                {
                    var operation = item.Delete ? Operations.Delete : item.Body is null ? Operations.Read : Operations.Write;
                    entry = (owner.State == SessionObjectState.New ? null
                            : await session.LoadAsync(c.Element, key, operation, forUpdate: true, [], cancellationToken))
                        ?? throw new KeelNotFoundException($"{path}: the element does not exist or cannot be changed.");
                    var current = entry.BaselineValues[inverse.Index];
                    if (current.IsNull || current.AsGuid != owner.Key || entry.State == SessionObjectState.Deleted)
                        throw new KeelNotFoundException($"{path}: the element does not exist or cannot be changed.");
                    if (item.Delete) session.Delete(entry);
                    else if (item.Body is { } b) session.Apply(entry, b.Values, b.Present);
                }
                entry.ErrorPath = path;
                if (item.Id is null)
                {
                    var values = new object?[c.Element.Members.Count];
                    var present = new bool[c.Element.Members.Count];
                    values[inverse.Index] = owner.Key;
                    present[inverse.Index] = true;
                    session.Apply(entry, values, present);
                }
            }
        }
    }

    private static string CollectionName(KeelCall call) =>
        call.Http.Request.RouteValues["name"] is string { Length: > 0 and <= 128 } name ? name : throw new KeelNotFoundException();

    /// <summary>Strict <c>{"ids":[guid,..]}</c>: distinct, at most <see cref="SqlCompilerOptions.MaxTake"/>.</summary>
    private static List<Guid> ParseIds(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 8 });
        var ids = new List<Guid>();
        var seen = false;
        const string shape = "The body must be {\"ids\": [guid, ..]}.";
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new KeelQueryException(shape);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("ids") || seen) throw new KeelQueryException(shape);
            seen = true;
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) throw new KeelQueryException(shape);
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.String || !reader.TryGetGuid(out var id)) throw new KeelQueryException(shape);
                if (ids.Contains(id)) throw new KeelQueryException("'ids' contains duplicates.");
                if (ids.Count == SqlCompilerOptions.MaxTake) throw new KeelQueryException($"At most {SqlCompilerOptions.MaxTake} ids are allowed.");
                ids.Add(id);
            }
        }
        if (!seen || ids.Count == 0) throw new KeelQueryException(shape);
        if (reader.Read()) throw new KeelQueryException(shape);
        return ids;
    }
}
