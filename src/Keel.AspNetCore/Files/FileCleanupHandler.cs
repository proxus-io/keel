using System.Text.Json;
using Keel.Data.Postgres.Files;
using Keel.Events;
using Keel.Runtime.Files;
using Keel.Runtime.Query;
using Keel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Files;

/// <summary>
/// Built-in outbox consumer <c>keel.files.cleanup</c> (registered when the dispatcher is configured): on <see cref="FileTopics.Expire"/>
/// (pending past <c>Keel:Files:PendingTtlHours</c>) and <see cref="FileTopics.Detached"/> (after <c>Keel:Files:DetachedGraceHours</c>) it
/// deletes the <c>keel.file</c> row when it is still pending or detached — a no-op once the file was attached; the restrict FK refuses
/// referenced rows anyway — and then the blob. Idempotent (redelivery finds no row and deletes nothing).
/// </summary>
public sealed class FileCleanupHandler : IKeelEventHandler
{
    public const string ConsumerName = "keel.files.cleanup";

    public string Name => ConsumerName;

    public IReadOnlyCollection<string> Topics { get; } = [FileTopics.Expire, FileTopics.Detached];

    public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
    {
        if (ParseFileId(e.Payload.Span) is not { } fileId) return; // malformed payloads are not retried
        var runtime = context.Services.GetRequiredService<KeelRuntime>();
        var blobs = context.Services.GetRequiredService<IBlobStore>();
        await DeleteAsync(runtime, blobs, e.TenantId, fileId, cancellationToken);
    }

    /// <summary>Deletes one unused file (row, then blob); true when it was removed.</summary>
    public static async Task<bool> DeleteAsync(KeelRuntime runtime, IBlobStore blobs, Guid tenantId, Guid fileId, CancellationToken ct)
    {
        var ctx = CriteriaContext.For(new CurrentUser(Guid.Empty, tenantId, "system", [Runtime.Security.SystemPermissions.RoleName]),
            runtime.Time.GetUtcNow());
        if (!await new PgFileStore(runtime.Postgres.DataSource).DeleteUnusedAsync(ctx, fileId, ct)) return false;
        await blobs.DeleteAsync(new BlobKey(tenantId, fileId), ct);
        return true;
    }

    internal static Guid? ParseFileId(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isId = reader.ValueTextEquals("fileId"u8);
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
