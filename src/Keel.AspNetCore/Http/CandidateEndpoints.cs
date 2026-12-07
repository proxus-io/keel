using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.Json;
using Keel.Runtime.Query;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>POST /api/data/{entityId}/candidates/{member}</c>: the objects a reference member may point to, as a rows page of the target entity
/// (multi-column lookups and the lookup popup). The body (<see cref="CandidatesRequestJson"/>) carries the holder's current, unsaved
/// parameter values (<c>this</c>) and a rows query; the server binds the member's data source criteria
/// (<see cref="ReferenceAttribute{TTarget}.DataSourceCriteria"/>) with those values and ANDs it with the query filter. The result is exactly
/// what the caller's own query of the target with that filter returns — tenant, target read permissions and member read permissions
/// (also of the criteria's fields) apply — so it reveals nothing the caller could not query directly. Saves re-check the data source on
/// the final values (<c>DataSourceValidator</c>): the client's parameter values are never trusted for writes.
/// <para>An unknown member, a non-reference, and a member the caller can neither read nor write share one 400 message.</para>
/// </summary>
internal static class CandidateEndpoints
{
    public static async Task QueryAsync(KeelCall call)
    {
        var holder = DataEndpoints.RequireEntity(call);
        var member = Member(call, holder);
        using var body = await call.ReadBodyAsync();
        var request = CandidatesRequestJson.Parse(body.WrittenSpan);
        foreach (var name in request.This.Keys)
            if (!member.DataSourceParameters.Contains(name))
                throw new KeelQueryException($"'{Truncate(name)}' is not a parameter of this lookup.");

        var filter = request.Query.Filter;
        if (DataSourceCriteria.Of(member) is { } criteria)
        {
            var bound = DataSourceCriteria.Bind(criteria, name => request.This.TryGetValue(name, out var value) ? value : null);
            filter = filter is null ? bound : new GroupNode(GroupOperator.And, [bound, filter]);
        }
        var query = new QueryRequest
        {
            Filter = filter, Sort = request.Query.Sort, Select = request.Query.Select, Take = request.Query.Take, After = request.Query.After,
        };
        var target = call.Runtime.Registry.Get(member.ReferenceEntityId!);
        await call.UseObjectSetsAsync(request.Query.Filter);
        await using var response = new JsonResponse();
        await call.Runtime.Postgres.QueryAsync(target, query, call.Permissions.For(target), call.Context, response.Writer, call.Aborted);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static MemberDescriptor Member(KeelCall call, EntityDescriptor holder)
    {
        var name = call.Http.Request.RouteValues["member"] as string;
        var permissions = call.Permissions.For(holder);
        if (name is { Length: > 0 and <= 256 } && holder.FindMember(name) is { ReferenceEntityId: not null } m
            && (permissions.CanRead || permissions.CanCreate || permissions.CanWrite)
            && (permissions.CanReadMember(m.Index) || permissions.CanWriteMember(m.Index) || permissions.CanCreateMember(m.Index)))
            return m;
        throw new KeelQueryException("Unknown or inaccessible reference member.");
    }

    private static string Truncate(string s) => s.Length <= 64 ? s : s[..64] + "...";
}
