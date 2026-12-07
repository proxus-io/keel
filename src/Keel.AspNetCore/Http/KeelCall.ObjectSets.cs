using Keel.Criteria;
using Keel.Data.Postgres.ObjectSets;
using Keel.Runtime.ObjectSets;
using Keel.Runtime.Query;

namespace Keel.AspNetCore.Http;

public sealed partial class KeelCall
{
    /// <summary>
    /// The object sets this caller may see, by name: code sets of the modules, then the tenant's shared and the caller's own personal sets
    /// (another user's personal set is never loaded). Loaded per request — no cross-user cache.
    /// </summary>
    internal ObjectSetLoader ObjectSetLoader => async (names, ct) =>
    {
        var list = new List<ObjectSetDefinition>(Runtime.ObjectSets.Named(names));
        list.AddRange(await ObjectSetStore.FindAsync(Context, Runtime.Registry, names, ct));
        return list;
    };

    internal PgObjectSetStore ObjectSetStore => new(Runtime.Postgres.DataSource);

    /// <summary>
    /// Resolves the <c>inSet</c> nodes of <paramref name="filter"/> for this caller (<see cref="ObjectSetResolver"/>) and puts them into
    /// <see cref="Context"/>, so every compile of the request sees them. Without <c>inSet</c> nothing is loaded.
    /// </summary>
    internal async ValueTask UseObjectSetsAsync(CriteriaNode? filter)
    {
        if (!ObjectSetRules.Contains(filter)) return;
        var resolved = await ObjectSetResolver.ResolveAsync(filter, ObjectSetLoader, new FieldResolver(Runtime.Registry), Permissions, Context, Aborted);
        Context = Context with { Sets = resolved };
    }
}
