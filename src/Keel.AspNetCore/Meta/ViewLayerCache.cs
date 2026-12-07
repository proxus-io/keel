using System.Collections.Concurrent;
using Keel.Data.Postgres.Views;
using Keel.Runtime;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Views;
using Keel.Views;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// Database view layers (<c>keel.model_difference</c>) cached per tenant (tenant + role rows) and per (tenant, user) (user rows) for
/// <see cref="KeelOptions.ViewLayerCacheDuration"/>; writes through the view endpoints invalidate locally (other nodes see changes after
/// the TTL). A missing table (migration not applied) is logged once and treated as "no layers": meta never fails because of it.
/// Merges are cached per stamp (the applicable rows' ids and versions), so equal inputs share one merged <see cref="IViewSource"/>.
/// </summary>
internal sealed partial class ViewLayerCache(KeelRuntime runtime)
{
    private const int MaxEntries = 2048;
    private sealed record Entry(IReadOnlyList<StoredViewLayer> Rows, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<Guid, Entry> _tenant = new();
    private readonly ConcurrentDictionary<(Guid Tenant, Guid User), Entry> _user = new();
    private readonly ConcurrentDictionary<string, LayeredViews> _merged = new(StringComparer.Ordinal);
    private int _missingLogged;
    private PgViewStore? _store;

    /// <summary>The store (created on first use, so hosts with database layers disabled never touch it).</summary>
    public PgViewStore Store => _store ??= new PgViewStore(runtime.Postgres.DataSource);

    /// <summary>Rows that apply to the caller in merge order: tenant, the caller's roles (by name), then the caller's user layer.</summary>
    public async Task<IReadOnlyList<StoredViewLayer>> ApplicableAsync(CriteriaContext ctx, EffectivePermissions permissions, CancellationToken ct)
    {
        if (!runtime.Options.DatabaseViewLayers) return [];
        var tenant = await LoadAsync(_tenant, ctx.TenantId, () => Store.LoadTenantLayersAsync(ctx, ct));
        var user = runtime.Options.AllowUserViewLayers ? await LoadAsync(_user, (ctx.TenantId, ctx.UserId), () => Store.LoadUserLayersAsync(ctx, ct)) : [];
        if (tenant.Count == 0 && user.Count == 0) return [];
        var roles = permissions.Roles.ToHashSet(StringComparer.Ordinal);
        return
        [
            .. tenant.Where(r => r.Layer == PgViewStore.TenantLayer),
            .. tenant.Where(r => r.Layer == PgViewStore.RoleLayer && roles.Contains(r.Scope)).OrderBy(r => r.Scope, StringComparer.Ordinal),
            .. user,
        ];
    }

    /// <summary>Tenant and role rows of the context's tenant (for the admin report).</summary>
    public Task<IReadOnlyList<StoredViewLayer>> TenantRowsAsync(CriteriaContext ctx, CancellationToken ct) =>
        runtime.Options.DatabaseViewLayers ? LoadAsync(_tenant, ctx.TenantId, () => Store.LoadTenantLayersAsync(ctx, ct)) : Task.FromResult<IReadOnlyList<StoredViewLayer>>([]);

    /// <summary>The code views merged with <paramref name="rows"/> (cached per stamp).</summary>
    public LayeredViews Merge(Guid tenantId, IReadOnlyList<StoredViewLayer> rows)
    {
        var stamp = Stamp(tenantId, rows);
        if (_merged.TryGetValue(stamp, out var cached)) return cached;
        if (_merged.Count > MaxEntries) _merged.Clear();
        return _merged.GetOrAdd(stamp, _ => LayeredViews.Build(runtime, rows, stamp));
    }

    public static string Stamp(Guid tenantId, IReadOnlyList<StoredViewLayer> rows) =>
        tenantId.ToString("N") + "|" + string.Join(",", rows.Select(r => r.Id.ToString("N") + ":" + r.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public void Invalidate(Guid tenantId, Guid? userId)
    {
        _tenant.TryRemove(tenantId, out _);
        if (userId is { } u) _user.TryRemove((tenantId, u), out _);
    }

    private async Task<IReadOnlyList<StoredViewLayer>> LoadAsync<TKey>(ConcurrentDictionary<TKey, Entry> cache, TKey key,
        Func<Task<List<StoredViewLayer>>> load) where TKey : notnull
    {
        var now = runtime.Time.GetUtcNow();
        if (cache.TryGetValue(key, out var entry) && entry.Expires > now) return entry.Rows;
        List<StoredViewLayer> rows;
        try
        {
            rows = await load();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            if (Interlocked.Exchange(ref _missingLogged, 1) == 0) LogMissingTable(runtime.Logger);
            rows = [];
        }
        if (cache.Count > MaxEntries) cache.Clear();
        cache[key] = new Entry(rows, now + runtime.Options.ViewLayerCacheDuration);
        return rows;
    }

    /// <summary>A stored row as a merge layer ("tenant" / "role" / "user"); unparsable rows yield an issue instead of ops.</summary>
    public static ViewLayer ToLayer(StoredViewLayer row, List<ViewMergeIssue> issues)
    {
        var name = LayerName(row.Layer);
        IReadOnlyList<ViewOp> ops;
        try
        {
            ops = ViewDiffJson.ParseOps(row.OpsJson);
        }
        catch (CriteriaFormatException ex)
        {
            issues.Add(new(name, row.Scope, row.ViewId, -1, "", ViewMergeCodes.InvalidValue, ex.Message));
            ops = [];
        }
        return new ViewLayer(name, row.Scope, new Dictionary<string, IReadOnlyList<ViewOp>>(StringComparer.Ordinal) { [row.ViewId] = ops });
    }

    public static string LayerName(short layer) => layer switch
    {
        PgViewStore.TenantLayer => "tenant",
        PgViewStore.RoleLayer => "role",
        _ => "user",
    };

    [LoggerMessage(EventId = 31, Level = LogLevel.Warning,
        Message = "Keel view layers: table keel.model_difference does not exist (apply the migrations); database view layers are ignored.")]
    private static partial void LogMissingTable(ILogger logger);
}

/// <summary>Code views overridden by the views database layers touched; appearance rules are unchanged.</summary>
internal sealed class LayeredViews : IViewSource
{
    private readonly ViewRegistry _base;
    private readonly Dictionary<string, ViewDefinition> _overrides;

    private LayeredViews(ViewRegistry @base, Dictionary<string, ViewDefinition> overrides, IReadOnlyList<ViewMergeIssue> issues, string stamp)
    {
        _base = @base;
        _overrides = overrides;
        Issues = issues;
        Stamp = stamp;
    }

    public IReadOnlyList<ViewMergeIssue> Issues { get; }
    public string Stamp { get; }

    public static LayeredViews Build(KeelRuntime runtime, IReadOnlyList<StoredViewLayer> rows, string stamp)
    {
        var issues = new List<ViewMergeIssue>();
        var layers = rows.Select(r => ViewLayerCache.ToLayer(r, issues)).ToList();
        var merged = ViewMerger.Merge(runtime.Registry, runtime.Views.Views, layers);
        issues.AddRange(merged.Issues);
        return new LayeredViews(runtime.Views, new Dictionary<string, ViewDefinition>(merged.Views, StringComparer.Ordinal), issues, stamp);
    }

    public ViewDefinition? Find(string viewId) => _overrides.TryGetValue(viewId, out var v) ? v : _base.Find(viewId);

    public IReadOnlyList<ViewDefinition> ViewsOf(string entityId)
    {
        var views = _base.ViewsOf(entityId);
        if (_overrides.Count == 0) return views;
        return [.. views.Select(v => _overrides.TryGetValue(v.Id, out var o) ? o : v)];
    }

    public IReadOnlyList<AppearanceRule> AppearanceOf(string entityId) => _base.AppearanceOf(entityId);
}
