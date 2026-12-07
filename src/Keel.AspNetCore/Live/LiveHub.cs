using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Live;
using Keel.Runtime.Security;
using Keel.Security;

namespace Keel.AspNetCore.Live;

/// <summary>
/// The node's real-time subscribers (singleton <see cref="ILiveSink"/>). Subscribers are kept per tenant (copy-on-write arrays under a
/// lock): a batch is only ever matched against the subscribers of its own tenant. Each change group is filtered per subscriber with
/// <see cref="LiveFilter"/> (memoized per <see cref="EffectivePermissions"/> instance within one publish — users with the same role set
/// share it). <see cref="Publish"/> never blocks: it only <c>TryWrite</c>s to bounded per-connection queues.
/// </summary>
public sealed partial class LiveHub : ILiveSink
{
    public const string ChangeEvent = "change", ResetEvent = "reset";

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, LiveSubscription[]> _byTenant = [];
    private readonly Dictionary<(Guid Tenant, Guid User), int> _perUser = [];
    private readonly Dictionary<string, LiveSubscription> _byConnection = new(StringComparer.Ordinal);
    private int _count;

    public LiveHub(KeelLiveOptions options, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        Options = options;
        Registry = registry;
        Telemetry = new TelemetryLiveBus(options, registry);
    }

    public KeelLiveOptions Options { get; }
    public ModelRegistry Registry { get; }

    /// <summary>Open subscriptions on this node.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>A new subscription, or null with the reason (per-user or per-node limit). Streams end when the host stops (the endpoint
    /// links <c>ApplicationStopping</c>), so clients reconnect to another node.</summary>
    /// <param name="viewAsAdmin">The administrator of a view-as stream (<paramref name="user"/> is then the viewed user): the per-user
    /// limit counts against the administrator, and <c>self</c> is never set (it would reveal which changes the viewed user made).</param>
    public LiveSubscription? TryAdd(CurrentUser user, EffectivePermissions permissions, out LiveRejection rejection, Guid? viewAsAdmin = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(permissions);
        lock (_lock)
        {
            if (_count >= Options.MaxConnections) { rejection = LiveRejection.NodeLimit; return null; }
            var key = (user.TenantId, viewAsAdmin ?? user.UserId);
            var perUser = _perUser.GetValueOrDefault(key);
            if (perUser >= Options.MaxConnectionsPerUser) { rejection = LiveRejection.UserLimit; return null; }
            var subscription = new LiveSubscription(this, user, permissions, Options.QueueCapacity, viewAsAdmin, Options.TelemetryQueueCapacity);
            _perUser[key] = perUser + 1;
            _byConnection[subscription.ConnectionId] = subscription;
            _byTenant[user.TenantId] = [.. _byTenant.GetValueOrDefault(user.TenantId) ?? [], subscription];
            _count++;
            KeelInstrumentation.LiveConnections.Add(1);
            rejection = LiveRejection.None;
            return subscription;
        }
    }

    internal void Remove(LiveSubscription subscription)
    {
        lock (_lock)
        {
            if (!_byTenant.TryGetValue(subscription.TenantId, out var subs) || Array.IndexOf(subs, subscription) < 0) return;
            _byConnection.Remove(subscription.ConnectionId);
            Telemetry.Remove(subscription);
            var rest = subs.Where(s => !ReferenceEquals(s, subscription)).ToArray();
            if (rest.Length == 0) _byTenant.Remove(subscription.TenantId);
            else _byTenant[subscription.TenantId] = rest;
            var key = (subscription.TenantId, subscription.LimitUserId);
            if (_perUser[key] <= 1) _perUser.Remove(key);
            else _perUser[key]--;
            _count--;
            KeelInstrumentation.LiveConnections.Add(-1);
        }
    }

    private LiveSubscription[] Snapshot(Guid tenant)
    {
        lock (_lock) return _byTenant.GetValueOrDefault(tenant) ?? [];
    }

    private LiveSubscription[] All()
    {
        lock (_lock) return [.. _byTenant.Values.SelectMany(s => s)];
    }

    public void Publish(LiveBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var subscribers = Snapshot(batch.TenantId);
        if (subscribers.Length == 0 || batch.Groups.Count == 0) return;
        var memo = new Dictionary<EffectivePermissions, List<LiveClientEvent>>(ReferenceEqualityComparer.Instance);
        var json = new Dictionary<(LiveClientEvent, bool), string>();
        var queued = 0L;
        foreach (var subscriber in subscribers)
        {
            if (!memo.TryGetValue(subscriber.Permissions, out var events))
            {
                events = [];
                foreach (var group in batch.Groups)
                    if (LiveFilter.For(group, subscriber.Permissions, self: false, Registry) is { } e) events.Add(e);
                memo[subscriber.Permissions] = events;
            }
            var self = batch.ActorId != Guid.Empty && batch.ActorId == subscriber.UserId && !subscriber.IsViewAs;
            foreach (var e in events)
            {
                if (!json.TryGetValue((e, self), out var data)) json[(e, self)] = data = ClientJson(e with { Self = self });
                if (subscriber.TryEnqueue(new LiveMessage(ChangeEvent, data))) queued++;
            }
        }
        if (queued > 0) KeelInstrumentation.LiveEvents.Add(queued);
    }

    /// <summary>Tells every subscriber of the node to refetch (events may have been lost).</summary>
    public void ResetAll(string reason)
    {
        var data = ResetJson(reason);
        foreach (var subscriber in All()) subscriber.TryEnqueue(new LiveMessage(ResetEvent, data));
    }

    /// <summary><c>{"entity":…,"op":…,"ids":[…]|null,"versions":["…"]|null,"self":false}</c>; versions are strings like <c>$version</c>.</summary>
    public static string ClientJson(LiveClientEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("entity", e.EntityId);
            w.WriteString("op", e.Op);
            if (e.Ids is { } ids)
            {
                w.WriteStartArray("ids");
                foreach (var id in ids) w.WriteStringValue(id);
                w.WriteEndArray();
            }
            else w.WriteNull("ids");
            if (e.Ids is not null && e.Versions is { } versions)
            {
                w.WriteStartArray("versions");
                foreach (var v in versions) w.WriteStringValue(v.ToString(System.Globalization.CultureInfo.InvariantCulture));
                w.WriteEndArray();
            }
            else w.WriteNull("versions");
            w.WriteBoolean("self", e.Self);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string ResetJson(string reason)
    {
        var buffer = new ArrayBufferWriter<byte>(48);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("reason", reason);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
