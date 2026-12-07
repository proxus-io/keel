using System.Collections.Concurrent;
using Keel.Metadata;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Live;
using Keel.Runtime.Query;

namespace Keel.AspNetCore.Live;

/// <summary>
/// The node's live telemetry fan-out. Ingest hands accepted rows to <see cref="Offer"/>: a lookup in an immutable index of (tenant,
/// telemetry entity) interests returns at once when nobody listens (locally, or on another node when the relay is on); otherwise the rows
/// are queued (bounded by <c>TelemetryQueuedRows</c>; beyond that they are dropped and the affected subscriptions get a <c>gap</c>).
/// <see cref="Drain"/> and <see cref="Tick"/> run on one loop (<see cref="TelemetryLiveService"/>; tests call them directly): drain feeds
/// every matching subscription's coalescer through its matchers (row-level permission + filter, in memory) and collects the rows other
/// nodes asked for; tick writes due frames (≤ maxHz each) and pending gaps into the streams' queues. Ingest never waits for any of it.
/// Tenants never mix: the index key carries the tenant, and rows only ever reach interests filed under their own tenant.
/// </summary>
public sealed class TelemetryLiveBus
{
    /// <summary>A node's announced interests expire after this long without a refresh.</summary>
    public const long RemoteInterestTtlMs = 30_000;
    /// <summary>Rows relayed per (tenant, entity) and second at most; beyond that remote subscribers get a gap.</summary>
    public const int MaxRelayRows = 5_000;

    private readonly KeelLiveOptions _options;
    private readonly ModelRegistry _registry;
    private readonly Lock _lock = new();
    private volatile Dictionary<(Guid, string), TelemetryInterest[]> _index = [];
    private volatile TelemetryInterest[] _all = [];
    private readonly ConcurrentQueue<(TelemetryLiveRows Rows, bool Remote)> _queue = new();
    private readonly ConcurrentQueue<(Guid Tenant, string Entity, long From)> _gaps = new();
    private readonly ConcurrentDictionary<(Guid, string), long> _remote = new();
    private readonly Dictionary<(Guid, string), Relay> _relay = [];
    private int _queuedRows;
    private int _keysVersion;

    private sealed class Relay(EntityDescriptor entity)
    {
        public EntityDescriptor Entity { get; } = entity;
        public List<TypedValue[]> Rows { get; } = [];
        public long From { get; set; } = long.MaxValue;
        public bool Overflow { get; private set; }

        public void MarkOverflow(long from)
        {
            Overflow = true;
            From = Math.Min(From, from);
            Rows.Clear();
        }
    }

    public TelemetryLiveBus(KeelLiveOptions options, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        _options = options;
        _registry = registry;
    }

    /// <summary>This node's id in relay notifications (its own notifications are ignored).</summary>
    public Guid Node { get; } = Guid.NewGuid();

    /// <summary>Set when rows are relayed to other nodes (<c>Keel:Live:Transport=postgres</c> with the relay running).</summary>
    public bool RelayEnabled { get; set; }

    /// <summary>Accepted subscriptions on this node.</summary>
    public int Count => _all.Length;

    /// <summary>Grows whenever the set of local (tenant, entity) keys changes (the relay re-announces its interests).</summary>
    public int KeysVersion => Volatile.Read(ref _keysVersion);

    /// <summary>The (tenant, telemetry entity) pairs this node has subscribers for.</summary>
    public IReadOnlyCollection<(Guid TenantId, string EntityId)> LocalKeys => _index.Keys;

    /// <summary>Does anybody (here, or on another node when relaying) listen to <paramref name="entityId"/> of <paramref name="tenant"/>?</summary>
    public bool Wants(Guid tenant, string entityId) => _index.ContainsKey((tenant, entityId)) || WantedRemotely(tenant, entityId);

    private bool WantedRemotely(Guid tenant, string entityId) =>
        RelayEnabled && !_remote.IsEmpty && _remote.TryGetValue((tenant, entityId), out var expires) && expires > Environment.TickCount64;

    /// <summary>Hands accepted rows to the bus; never blocks. Returns false when nobody listens or the rows were dropped (overload).</summary>
    public bool Offer(TelemetryLiveRows rows, bool remote = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Rows.Count == 0) return false;
        if (remote ? !_index.ContainsKey((rows.TenantId, rows.Entity.Id)) : !Wants(rows.TenantId, rows.Entity.Id)) return false;
        if (Interlocked.Add(ref _queuedRows, rows.Rows.Count) > _options.TelemetryQueuedRows)
        {
            Interlocked.Add(ref _queuedRows, -rows.Rows.Count);
            KeelInstrumentation.LiveDropped.Add(rows.Rows.Count);
            _gaps.Enqueue((rows.TenantId, rows.Entity.Id, Earliest(rows)));
            return false;
        }
        _queue.Enqueue((rows, remote));
        return true;
    }

    /// <summary>Feeds a relay notification of another node (rows, gap or interest); notifications of this node are ignored.</summary>
    public void Deliver(TelemetryRelayMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Node == Node) return;
        switch (message)
        {
            case TelemetryRelayRows r: Offer(r.Rows, remote: true); break;
            case TelemetryRelayGap g: _gaps.Enqueue((g.TenantId, g.EntityId, g.From)); break;
            case TelemetryRelayInterest i:
                var expires = Environment.TickCount64 + RemoteInterestTtlMs;
                foreach (var key in i.Keys) _remote[key] = expires;
                break;
        }
    }

    /// <summary>Dispatches every queued row batch and gap (the loop's half-step before <see cref="Tick"/>).</summary>
    public void Drain(DateTimeOffset now)
    {
        while (_gaps.TryDequeue(out var gap))
        {
            if (_index.TryGetValue((gap.Tenant, gap.Entity), out var interests))
                foreach (var interest in interests) interest.Coalescer.MarkGap(interest.Coalescer.GapStart(gap.From));
            if (RelayEnabled && WantedRemotely(gap.Tenant, gap.Entity)) RelayOf(gap.Tenant, _registry.Find(gap.Entity))?.MarkOverflow(gap.From);
        }
        while (_queue.TryDequeue(out var item))
        {
            Interlocked.Add(ref _queuedRows, -item.Rows.Rows.Count);
            Dispatch(item.Rows, now);
            if (!item.Remote && RelayEnabled && WantedRemotely(item.Rows.TenantId, item.Rows.Entity.Id))
            {
                var relay = RelayOf(item.Rows.TenantId, item.Rows.Entity)!;
                if (relay.Rows.Count + item.Rows.Rows.Count > MaxRelayRows) relay.MarkOverflow(Earliest(item.Rows));
                else relay.Rows.AddRange(item.Rows.Rows);
            }
        }
    }

    private Relay? RelayOf(Guid tenant, EntityDescriptor? entity)
    {
        if (entity is null) return null;
        if (!_relay.TryGetValue((tenant, entity.Id), out var relay)) _relay[(tenant, entity.Id)] = relay = new Relay(entity);
        return relay;
    }

    private void Dispatch(TelemetryLiveRows batch, DateTimeOffset now)
    {
        if (!_index.TryGetValue((batch.TenantId, batch.Entity.Id), out var interests)) return;
        var entity = batch.Entity;
        var nowMs = now.ToUnixTimeMilliseconds();
        var objects = new object?[]?[batch.Rows.Count];
        var evaluators = new Dictionary<TelemetryInterest, CriteriaEvaluator>(ReferenceEqualityComparer.Instance);
        var names = new FieldNames();
        for (var r = 0; r < batch.Rows.Count; r++)
        {
            var row = batch.Rows[r];
            var t = entity.TimeIndex >= 0 && !row[entity.TimeIndex].IsNull ? row[entity.TimeIndex].AsDateTime.ToUnixTimeMilliseconds() : nowMs;
            var index = r;
            object?[] Objects() => objects[index] ??= [.. row.Select(v => v.ToObject())];
            foreach (var interest in interests)
            {
                if (interest.Connection.TenantId != batch.TenantId) continue; // defence in depth: the index key carries the tenant
                foreach (var matcher in interest.Matchers)
                {
                    if (!ReferenceEquals(matcher.Source, entity)) continue;
                    CriteriaEvaluator? evaluator = null;
                    if (matcher.NeedsObjects && !evaluators.TryGetValue(interest, out evaluator))
                        evaluators[interest] = evaluator = new CriteriaEvaluator(_registry, interest.Context with { Now = now });
                    matcher.Apply(row, Objects, t, interest.Coalescer, evaluator, names);
                }
            }
        }
    }

    /// <summary>Writes due frames and pending gaps into the streams' queues. A frame that does not fit becomes a gap from the last
    /// delivered time; a gap is always sent before the next frame of its subscription.</summary>
    public void Tick(DateTimeOffset now)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        foreach (var interest in _all)
        {
            var c = interest.Coalescer;
            if (c.TakeGap(out var gapFrom)
                && !interest.Connection.TryEnqueueTelemetry(new LiveMessage(LiveSubscription.GapEvent, TelemetryCoalescer.GapJson(c.Key, gapFrom))))
            {
                c.MarkGap(gapFrom);
                continue;
            }
            if (nowMs < interest.NextDue || !c.HasData) continue;
            var from = c.GapStart(nowMs);
            var frame = c.Flush()!;
            interest.NextDue = nowMs + interest.IntervalMs;
            if (interest.Connection.TryEnqueueTelemetry(new LiveMessage(LiveSubscription.TelemetryEvent, frame)))
                KeelInstrumentation.LiveEvents.Add(1);
            else c.MarkGap(from);
        }
    }

    /// <summary>The rows (or gaps) collected for other nodes since the last call, per (tenant, entity).</summary>
    public List<(Guid TenantId, EntityDescriptor Entity, List<TypedValue[]> Rows, long? GapFrom)> TakeRelay()
    {
        var result = new List<(Guid, EntityDescriptor, List<TypedValue[]>, long?)>();
        foreach (var ((tenant, _), relay) in _relay)
            if (relay.Overflow || relay.Rows.Count > 0)
                result.Add((tenant, relay.Entity, relay.Overflow ? [] : [.. relay.Rows], relay.Overflow ? relay.From : null));
        _relay.Clear();
        return result;
    }

    /// <summary>Replaces the telemetry subscriptions of <paramref name="connection"/>. An item identical to one already active
    /// (same key and signature) keeps the active instance, so its sequence numbers and pending values continue.</summary>
    public void Replace(LiveSubscription connection, IReadOnlyList<TelemetryInterest> interests)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(interests);
        lock (_lock)
        {
            var old = connection.Telemetry;
            connection.Telemetry = [.. interests.Select(n => old.FirstOrDefault(o => o.Key == n.Key && o.Signature == n.Signature
                && ReferenceEquals(o.Permissions, n.Permissions)) ?? n)];
            _connections.Add(connection);
            Rebuild();
        }
    }

    internal void Remove(LiveSubscription connection)
    {
        lock (_lock)
        {
            connection.Telemetry = [];
            if (_connections.Remove(connection)) Rebuild();
        }
    }

    private readonly HashSet<LiveSubscription> _connections = new(ReferenceEqualityComparer.Instance);

    private void Rebuild()
    {
        // Connections are tracked here (not in the hub) so the bus can be used on its own.
        _connections.RemoveWhere(c => c.Telemetry.Length == 0);
        var index = new Dictionary<(Guid, string), List<TelemetryInterest>>();
        foreach (var c in _connections)
            foreach (var interest in c.Telemetry)
                foreach (var source in interest.Matchers.Select(m => m.Source.Id).Distinct(StringComparer.Ordinal))
                {
                    if (!index.TryGetValue((c.TenantId, source), out var list)) index[(c.TenantId, source)] = list = [];
                    list.Add(interest);
                }
        var keysChanged = index.Count != _index.Count || index.Keys.Any(k => !_index.ContainsKey(k));
        _index = index.ToDictionary(p => p.Key, p => p.Value.ToArray());
        _all = [.. _connections.SelectMany(c => c.Telemetry)];
        if (keysChanged) Interlocked.Increment(ref _keysVersion);
    }

    private static long Earliest(TelemetryLiveRows rows)
    {
        var entity = rows.Entity;
        var min = long.MaxValue;
        if (entity.TimeIndex >= 0)
            foreach (var row in rows.Rows)
                if (!row[entity.TimeIndex].IsNull) min = Math.Min(min, row[entity.TimeIndex].AsDateTime.ToUnixTimeMilliseconds());
        return min == long.MaxValue ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : min;
    }
}
