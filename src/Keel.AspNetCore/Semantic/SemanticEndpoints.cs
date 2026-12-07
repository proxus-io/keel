using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Runtime;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Semantic;
using Keel.Runtime.Sql;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Keel.AspNetCore.Semantic;

/// <summary>
/// Linked data (<c>Keel:Semantic:Enabled</c>, see <see cref="KeelSemanticOptions"/>):
/// <list type="bullet">
/// <item><c>GET /api/semantic/context</c>: the JSON-LD 1.1 context of the caller's readable entities and members
/// (<see cref="JsonLdWriter"/>), <c>application/ld+json</c>, cached per effective role set (a pure function of model + role set; strong
/// <c>ETag</c>, 304 on <c>If-None-Match</c>). Another role set never shares a document.</item>
/// <item><c>GET /api/data/{entity}/{id}</c> with <c>Accept: application/ld+json</c>: the object as JSON-LD — inline context of its entity,
/// <c>@id</c> (<c>{BaseIri}{EntityId}/{id}</c>, tenant from the token), <c>@type</c>, readable members only (same read predicate and
/// member permissions as the JSON GET), references to readable targets as <c>{"@id": ...}</c>, enums as SKOS concepts with
/// <c>prefLabel</c> language maps.</item>
/// </list>
/// </summary>
internal static class SemanticEndpoints
{
    private const int MaxDocuments = 2048;
    private static readonly ConditionalWeakTable<KeelRuntime, State> States = new();

    /// <summary>Per runtime: the vocabulary, the labels and the context documents per role set.</summary>
    internal sealed class State(KeelRuntime runtime)
    {
        public SemanticVocabulary Vocabulary { get; } = new(runtime.Registry, runtime.Options.Semantic.VocabularyIri);
        public SemanticLabels Labels { get; } = new(runtime.Catalog);
        public ConcurrentDictionary<EffectivePermissions, (byte[] Body, string ETag)> Contexts { get; } = new();
    }

    internal static State StateOf(KeelRuntime runtime) => States.GetValue(runtime, static r => new State(r));

    /// <summary>The context document of a role set (built once per role set).</summary>
    internal static (byte[] Body, string ETag) Context(KeelRuntime runtime, EffectivePermissions permissions)
    {
        var state = StateOf(runtime);
        if (state.Contexts.TryGetValue(permissions, out var cached)) return cached;
        if (state.Contexts.Count > MaxDocuments) state.Contexts.Clear();
        return state.Contexts.GetOrAdd(permissions, static (p, s) =>
        {
            using var buffer = new PooledBufferWriter(8 * 1024);
            using (var w = new Utf8JsonWriter(buffer)) JsonLdWriter.WriteContextDocument(w, s.Vocabulary, SemanticScope.For(p));
            var body = buffer.WrittenSpan.ToArray();
            return (body, "\"" + Convert.ToHexStringLower(SHA256.HashData(body).AsSpan(0, 16)) + "\"");
        }, state);
    }

    public static async Task ContextAsync(KeelCall call)
    {
        if (!call.Runtime.Options.Semantic.Enabled) throw new KeelNotFoundException();
        var (body, etag) = Context(call.Runtime, call.Permissions);
        var response = call.Http.Response;
        response.Headers.ETag = etag;
        response.Headers.CacheControl = "private, no-cache";
        response.Headers.Vary = "Authorization";
        if (EntityTagHeaderValue.TryParseList(call.Http.Request.Headers.IfNoneMatch, out var tags)
            && tags.Any(t => t.Equals(EntityTagHeaderValue.Any) || string.Equals(t.Tag.Value, etag, StringComparison.Ordinal)))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        await SendAsync(call.Http, body);
    }

    /// <summary>Does the request prefer JSON-LD (an <c>application/ld+json</c> entry with q &gt; 0 that no <c>application/json</c> entry
    /// outranks)? Always false when <c>Keel:Semantic:Enabled</c> is off.</summary>
    public static bool WantsJsonLd(KeelCall call)
    {
        if (!call.Runtime.Options.Semantic.Enabled) return false;
        var accept = call.Http.Request.Headers.Accept;
        if (accept.Count == 0 || !MediaTypeHeaderValue.TryParseList(accept, out var types)) return false;
        double ld = -1, json = -1;
        foreach (var t in types)
        {
            var q = t.Quality ?? 1;
            if (t.MediaType.Equals(JsonLdWriter.MediaType, StringComparison.OrdinalIgnoreCase)) ld = Math.Max(ld, q);
            else if (t.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)) json = Math.Max(json, q);
        }
        return ld > 0 && ld >= json;
    }

    /// <summary><c>GET data/{entity}/{id}</c> as JSON-LD (see the class remarks); 404 when missing or not readable.</summary>
    public static async Task GetObjectAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var permissions = call.Permissions.For(entity);
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildGetById(entity, id, permissions, call.Context);
        var rows = await postgres.ReadRowsAsync(spec, call.Context, call.Aborted);
        if (rows.Count == 0) throw new KeelNotFoundException();
        var values = entity.Members.Select(m => TypedValue.Null(m.DataType)).ToArray();
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member, Member: { } m } && ReferenceEquals(m, entity.Members[m.Index])
                && permissions.CanReadMember(m.Index))
                values[m.Index] = rows[0][i];
        values[entity.KeyIndex] = TypedValue.Guid(id);
        var state = StateOf(call.Runtime);
        using var buffer = new PooledBufferWriter(4 * 1024);
        using (var w = new Utf8JsonWriter(buffer))
            JsonLdWriter.WriteObject(w, state.Vocabulary, SemanticScope.For(call.Permissions), state.Labels, entity, values,
                call.Runtime.Options.Semantic.BaseIri, call.Context.TenantId, call.Permissions);
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.Headers.Vary = "Accept";
        await SendAsync(call.Http, buffer.WrittenMemory);
    }

    private static async Task SendAsync(HttpContext http, ReadOnlyMemory<byte> body)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = JsonLdWriter.MediaType + "; charset=utf-8";
        http.Response.ContentLength = body.Length;
        await http.Response.Body.WriteAsync(body, http.RequestAborted);
    }
}
