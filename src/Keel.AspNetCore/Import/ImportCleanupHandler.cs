using System.Text.Json;
using Keel.Data.Postgres.Import;
using Keel.Events;
using Keel.Runtime.Files;
using Keel.Runtime.Query;
using Keel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Import;

/// <summary>
/// Built-in outbox consumer <c>keel.import.cleanup</c> (registered when the dispatcher is configured): on <see cref="ImportTopics.Expire"/>
/// (<c>Keel:Import:TtlMinutes</c> after the upload) it deletes the <c>keel.import</c> row of the tenant — whoever owns it — and then the
/// uploaded file. Idempotent: a redelivery or an already deleted job finds no row and deletes nothing. Without a dispatcher every upload
/// sweeps the caller's own expired jobs instead.
/// </summary>
public sealed class ImportCleanupHandler : IKeelEventHandler
{
    public const string ConsumerName = "keel.import.cleanup";

    public string Name => ConsumerName;

    public IReadOnlyCollection<string> Topics { get; } = [ImportTopics.Expire];

    public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
    {
        if (ParseImportId(e.Payload.Span) is not { } importId) return; // malformed payloads are not retried
        var runtime = context.Services.GetRequiredService<KeelRuntime>();
        var blobs = context.Services.GetRequiredService<IBlobStore>();
        var ctx = CriteriaContext.For(new CurrentUser(Guid.Empty, e.TenantId, "system", [Runtime.Security.SystemPermissions.RoleName]),
            runtime.Time.GetUtcNow());
        if (await new PgImportStore(runtime.Postgres.DataSource).DeleteExpiredAsync(ctx, importId, cancellationToken))
            await blobs.DeleteAsync(new BlobKey(e.TenantId, importId), cancellationToken);
    }

    internal static Guid? ParseImportId(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isId = reader.ValueTextEquals("importId"u8);
                reader.Read();
                if (isId && reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var id)) return id;
                reader.Skip();
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
