using System.Text.Json;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Views;
using Keel.Runtime;
using Keel.Runtime.Query;
using Keel.Runtime.Views;
using Keel.Views;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Saved list view variants of the caller: <c>GET|POST /api/views/{viewId}/variants</c>, <c>PUT|DELETE /api/views/{viewId}/variants/{id}</c>
/// (<c>If-Match</c> version). Rows are owner-only (explicit <c>owner_id</c> predicates plus the RESTRICTIVE owner policy); another user's
/// variant is 404 like a missing one. The state is validated with the caller's permissions (<see cref="VariantStateJson"/>).
/// </summary>
internal static class VariantEndpoints
{
    private const int MaxBodyBytes = VariantStateJson.MaxBytes + 1024;

    private static (ViewDefinition View, Keel.Metadata.EntityDescriptor Entity, PgViewStore Store) Resolve(KeelCall call)
    {
        var (view, entity) = ViewEndpoints.View(call);
        if (view.Kind != ViewKind.List) throw new KeelQueryException("Variants are supported for list views only.");
        return (view, entity, call.Runtime.ViewLayers.Store);
    }

    public static async Task ListAsync(KeelCall call)
    {
        var (view, _, store) = Resolve(call);
        var variants = await store.ListVariantsAsync(call.Context, view.Id, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartArray();
        foreach (var v in variants)
        {
            w.WriteStartObject();
            w.WriteString("id", v.Id);
            w.WriteString("name", v.Name);
            w.WriteBoolean("isDefault", v.IsDefault);
            w.WritePropertyName("state");
            w.WriteRawValue(v.StateJson);
            w.WriteNumber("version", v.Version);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task CreateAsync(KeelCall call)
    {
        var (view, entity, store) = Resolve(call);
        var body = await ReadAsync(call, entity);
        if (await store.CountVariantsAsync(call.Context, view.Id, call.Aborted) >= VariantStateJson.MaxVariantsPerView)
            throw new KeelQueryException($"At most {VariantStateJson.MaxVariantsPerView} variants per view.");
        var (result, id, version) = await store.CreateVariantAsync(call.Context, view.Id, body.Name, body.IsDefault, body.State, call.Aborted);
        if (result == VariantWrite.DuplicateName) throw Duplicate();
        call.Http.Response.Headers.Location = $"{call.Http.Request.PathBase}{call.Http.Request.Path}/{id:D}";
        await SendVersionAsync(call, version, StatusCodes.Status201Created, id);
    }

    public static async Task UpdateAsync(KeelCall call)
    {
        var (view, entity, store) = Resolve(call);
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        var body = await ReadAsync(call, entity);
        var (result, version) = await store.UpdateVariantAsync(call.Context, view.Id, id, body.Name, body.IsDefault, body.State, expected, call.Aborted);
        switch (result)
        {
            case VariantWrite.NotFound: throw new KeelNotFoundException();
            case VariantWrite.Conflict: throw new KeelConcurrencyException();
            case VariantWrite.DuplicateName: throw Duplicate();
        }
        await SendVersionAsync(call, version, StatusCodes.Status200OK, null);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        var (view, _, store) = Resolve(call);
        var id = call.ObjectId();
        switch (await store.DeleteVariantAsync(call.Context, view.Id, id, call.IfMatchVersion(), call.Aborted))
        {
            case VariantWrite.NotFound: throw new KeelNotFoundException();
            case VariantWrite.Conflict: throw new KeelConcurrencyException();
        }
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static KeelConflictException Duplicate() => new("A variant with this name already exists.");

    private static async Task SendVersionAsync(KeelCall call, long version, int status, Guid? id)
    {
        await using var response = new JsonResponse();
        response.Writer.WriteStartObject();
        if (id is { } g) response.Writer.WriteString("id", g);
        response.Writer.WriteNumber("version", version);
        response.Writer.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, status);
    }

    private sealed record Body(string Name, bool IsDefault, string State);

    /// <summary>The <c>filter</c> of a state (null when absent or not well-formed: the strict validation reports that).</summary>
    private static Keel.Criteria.CriteriaNode? FilterOf(byte[] state)
    {
        try
        {
            using var document = JsonDocument.Parse(state);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("filter", out var filter)
                && filter.ValueKind == JsonValueKind.Object ? Keel.Runtime.Json.CriteriaJson.Parse(filter.GetRawText()) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeelQueryException)
        {
            return null;
        }
    }

    /// <summary>Strict <c>{"name":"..","isDefault":false,"state":{..}}</c>; the state is validated and stored verbatim.</summary>
    private static async Task<Body> ReadAsync(KeelCall call, Keel.Metadata.EntityDescriptor entity)
    {
        using var buffer = await call.ReadBodyAsync();
        if (buffer.WrittenCount > MaxBodyBytes) throw new KeelQueryException($"The variant exceeds {VariantStateJson.MaxBytes} bytes.");
        var (name, isDefault, state) = VariantStateJson.ParseRequest(buffer.WrittenSpan);
        if (VariantStateJson.NameError(name) is { } error) throw new KeelValidationException("name", error);
        if (state is null) throw new KeelValidationException("state", "The state is required.");
        await call.UseObjectSetsAsync(FilterOf(state)); // a saved filter may name object sets: validated for the caller like the others
        VariantStateJson.Validate(state, new FieldResolver(call.Runtime.Registry), entity, call.Permissions.For(entity), call.Context);
        return new Body(name!, isDefault, System.Text.Encoding.UTF8.GetString(state));
    }
}
