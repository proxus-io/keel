using System.Text.Json;
using Keel.Events;
using Keel.Runtime.Files;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Schedules;

/// <summary>
/// Built-in outbox consumer <c>keel.mail</c> (registered when the dispatcher is configured and schedules are on): delivers one e-mail per
/// event through <see cref="IKeelMailSender"/>. Payload: <c>{"to","toName"?,"subject","text","html"?,"fileId"?,"fileName"?,"contentType"?}</c>;
/// the attachment is read from the blob store (a file that expired in the meantime is left out). Delivery is at least once: a failed
/// send throws, so the dispatcher retries with backoff and dead-letters after <c>Keel:Outbox:MaxAttempts</c> (<c>keel outbox list --dead</c>).
/// </summary>
public sealed class MailHandler : IKeelEventHandler
{
    public const string ConsumerName = "keel.mail", Topic = "keel.mail";
    public const int MaxPayloadBytes = 512 * 1024;

    public string Name => ConsumerName;

    public IReadOnlyCollection<string> Topics { get; } = [Topic];

    public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        if (Parse(e.Payload.Span) is not { } mail) return; // malformed payloads are not retried
        var sender = context.Services.GetRequiredService<IKeelMailSender>();
        if (!sender.IsEnabled) throw new InvalidOperationException("Keel:Mail is not configured; the message stays in the outbox.");
        KeelMailAttachment? attachment = null;
        if (mail.FileId is { } fileId)
        {
            var blobs = context.Services.GetRequiredService<IBlobStore>();
            await using var stream = await blobs.OpenReadAsync(new BlobKey(e.TenantId, fileId), cancellationToken);
            if (stream is not null)
            {
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                attachment = new KeelMailAttachment(mail.FileName ?? "report", mail.ContentType ?? "application/octet-stream", buffer.ToArray());
            }
        }
        await sender.SendAsync(new KeelMailMessage(mail.To, mail.ToName, mail.Subject, mail.Text, mail.Html, attachment), cancellationToken);
    }

    internal sealed record MailPayload(string To, string? ToName, string Subject, string Text, string? Html, Guid? FileId, string? FileName, string? ContentType);

    public static string Payload(string to, string? toName, string subject, string text, string? html, Guid? fileId, string? fileName, string? contentType)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("to", to);
            if (toName is not null) w.WriteString("toName", toName);
            w.WriteString("subject", subject);
            w.WriteString("text", text);
            if (html is not null) w.WriteString("html", html);
            if (fileId is { } id) w.WriteString("fileId", id);
            if (fileName is not null) w.WriteString("fileName", fileName);
            if (contentType is not null) w.WriteString("contentType", contentType);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static MailPayload? Parse(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaxPayloadBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var r = doc.RootElement;
            string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (S("to") is not { } to || S("subject") is not { } subject || S("text") is not { } text) return null;
            Guid? file = r.TryGetProperty("fileId", out var f) && f.ValueKind == JsonValueKind.String && f.TryGetGuid(out var g) ? g : null;
            return new MailPayload(to, S("toName"), subject, text, S("html"), file, S("fileName"), S("contentType"));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
