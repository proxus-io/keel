using Keel.Data.ClickHouse;
using Keel.Events;
using Keel.Runtime.Audit;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Events;

/// <summary>Built-in consumer <c>keel.audit.clickhouse</c> (<c>Keel:Audit:ClickHouse</c>): copies each commit's audit rows to ClickHouse
/// <c>keel_audit</c>; the event id is the insert deduplication token, so a retried delivery is not stored twice.</summary>
internal sealed class ClickHouseAuditHandler : IKeelEventHandler
{
    public const string ConsumerName = "keel.audit.clickhouse";

    public string Name => ConsumerName;
    public IReadOnlyCollection<string> Topics { get; } = [KeelTopics.Audit];

    public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
    {
        var rows = AuditPayload.Read(e.Payload.Span);
        if (rows.Count == 0) return;
        var client = context.Services.GetRequiredService<KeelRuntime>().ClickHouse.Client;
        await ClickHouseAuditSink.InsertAsync(client, rows, e.Id.ToString("N"), cancellationToken);
    }
}
