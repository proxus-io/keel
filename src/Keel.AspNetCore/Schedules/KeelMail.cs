using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;

namespace Keel.AspNetCore.Schedules;

/// <summary>An attachment of an outgoing e-mail.</summary>
public sealed record KeelMailAttachment(string FileName, string ContentType, ReadOnlyMemory<byte> Content);

/// <summary>One outgoing e-mail to one recipient: a plain-text body and an optional HTML alternative.</summary>
public sealed record KeelMailMessage(string To, string? ToName, string Subject, string Text, string? Html, KeelMailAttachment? Attachment = null);

/// <summary>
/// Sends e-mail (pluggable: register your own implementation to use a provider API). Called by the outbox consumer <c>keel.mail</c>, so a
/// failure (an exception) is retried with backoff and dead-lettered after <c>Keel:Outbox:MaxAttempts</c>.
/// </summary>
public interface IKeelMailSender
{
    /// <summary>Is the sender able to deliver (otherwise schedules deliver in-app only and no mail events are written)?</summary>
    bool IsEnabled { get; }

    Task SendAsync(KeelMailMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// The built-in sender on <see cref="SmtpClient"/> (<c>System.Net.Mail</c>, part of the framework, trimming- and AOT-safe; no package):
/// SMTP with STARTTLS and AUTH, or — for development — <c>Keel:Mail:PickupDirectory</c>, where every message is written as an <c>.eml</c>
/// file instead of being sent. <see cref="SmtpClient"/> is not recommended by Microsoft for new protocol features (no OAuth, no
/// pipelining) but supports exactly what notification mail needs; hosts needing more register their own <see cref="IKeelMailSender"/>.
/// </summary>
public sealed class SmtpMailSender(KeelMailOptions options) : IKeelMailSender
{
    public bool IsEnabled => options.IsConfigured;

    public async Task SendAsync(KeelMailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!IsEnabled) throw new InvalidOperationException("Keel:Mail is not configured.");
        using var mail = new MailMessage
        {
            From = new MailAddress(options.From!, options.FromName, Encoding.UTF8),
            Subject = Clean(message.Subject),
            SubjectEncoding = Encoding.UTF8,
            Body = message.Text,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false,
        };
        mail.To.Add(new MailAddress(message.To, message.ToName, Encoding.UTF8));
        if (message.Html is not null)
            mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.Html, Encoding.UTF8, MediaTypeNames.Text.Html));
        if (message.Attachment is { } a)
            mail.Attachments.Add(new Attachment(new MemoryStream(a.Content.ToArray(), writable: false), Clean(a.FileName), a.ContentType));
        using var client = new SmtpClient { Timeout = (int)options.Timeout.TotalMilliseconds };
        if (options.PickupDirectory is { Length: > 0 } pickup)
        {
            Directory.CreateDirectory(pickup);
            client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = Path.GetFullPath(pickup);
        }
        else
        {
            client.Host = options.Host!;
            client.Port = options.Port;
            client.EnableSsl = options.EnableSsl;
            client.DeliveryMethod = SmtpDeliveryMethod.Network;
            if (options.UserName is { Length: > 0 } user) client.Credentials = new NetworkCredential(user, options.Password);
        }
        await client.SendMailAsync(mail, cancellationToken);
    }

    /// <summary>Header-safe text: no line breaks or other control characters.</summary>
    public static string Clean(string value) => new([.. value.Where(c => !char.IsControl(c))]);
}
