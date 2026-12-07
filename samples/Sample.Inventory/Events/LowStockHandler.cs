using System.Collections.Concurrent;
using Keel.Events;

namespace Sample.Inventory;

/// <summary>A product whose stock fell below the threshold after a booked movement.</summary>
public sealed record LowStockAlert(Guid TenantId, Guid ProductId, string ProductName, int Stock, Guid EventId);

/// <summary>Recent low-stock alerts (bounded, newest last); a real application would send mail or open a task instead.</summary>
public sealed class LowStockAlerts
{
    public const int Capacity = 1000;
    private readonly ConcurrentQueue<LowStockAlert> _alerts = new();

    public IReadOnlyCollection<LowStockAlert> Recent => _alerts;

    public void Add(LowStockAlert alert)
    {
        // Idempotent per (event, product): the outbox delivers at least once.
        if (_alerts.Any(a => a.EventId == alert.EventId && a.ProductId == alert.ProductId)) return;
        _alerts.Enqueue(alert);
        while (_alerts.Count > Capacity && _alerts.TryDequeue(out _)) { }
    }
}

/// <summary>
/// Outbox consumer of new stock movements (<c>entity.changed/Inventory.StockMovement</c>): after the movement's transaction committed,
/// it re-reads the product in a system session of the event's tenant and records an alert when the stock is below the threshold.
/// Registered explicitly in the host: <c>services.AddKeelEventHandler(sp =&gt; new LowStockHandler(sp.GetRequiredService&lt;LowStockAlerts&gt;()))</c>.
/// </summary>
public sealed class LowStockHandler(LowStockAlerts alerts, int threshold = 10) : IKeelEventHandler
{
    public string Name => "Sample.LowStock";

    public IReadOnlyCollection<string> Topics { get; } = [KeelTopics.EntityChangedOf("Inventory.StockMovement")];

    public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
    {
        var changed = e.AsEntityChanged();
        if (changed.Op != "create") return;
        await using var session = context.CreateSystemSession("low-stock check");
        var products = new HashSet<Guid>();
        foreach (var id in changed.Ids)
            if (await session.GetAsync<StockMovement>(id, cancellationToken: cancellationToken) is { } movement) products.Add(movement.ProductId);
        foreach (var productId in products)
            if (await session.GetAsync<Product>(productId, cancellationToken: cancellationToken) is { } product && product.Stock < threshold)
                alerts.Add(new LowStockAlert(e.TenantId, product.Id, product.Name, product.Stock, e.Id));
    }
}
