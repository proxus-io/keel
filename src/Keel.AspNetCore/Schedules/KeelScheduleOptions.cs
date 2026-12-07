using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Schedules;

/// <summary>
/// Scheduled reports, subscriptions and the notification center (<c>Keel:Schedules:*</c>; values outside their range fail at startup):
/// <c>Enabled</c> (true), <c>PollSeconds</c> (30, 5..3600: how often each node claims due schedules), <c>BatchSize</c> (20, 1..500),
/// <c>MaxPerUser</c> (50 schedules), <c>MaxRecipients</c> (10 besides the owner, 0..100), <c>MaxFileBytes</c> (10 MiB report file),
/// <c>FileRetentionHours</c> (24, 1..720: download links of report files), <c>NotificationRetentionDays</c> (30, 1..3650),
/// <c>MaxFailures</c> (5 consecutive failures pause a schedule, 1..100), <c>RunTimeoutSeconds</c> (120, 5..3600 per report),
/// <c>MaxWatchRows</c> (500 rows remembered per subscription, 1..5000), <c>MaxDigestItems</c> (50 lines per notification, 1..500) and
/// <c>RequireCapability</c> (false: every authenticated user may schedule what they can read unless a role has <c>DenySchedules()</c>;
/// true: only administrative roles and roles with <c>AllowSchedules()</c>).
/// </summary>
public sealed class KeelScheduleOptions
{
    public bool Enabled { get; set; } = true;
    public TimeSpan Poll { get; set; } = TimeSpan.FromSeconds(30);
    public int BatchSize { get; set; } = 20;
    public int MaxPerUser { get; set; } = 50;
    public int MaxRecipients { get; set; } = 10;
    public long MaxFileBytes { get; set; } = 10L * 1024 * 1024;
    public TimeSpan FileRetention { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan NotificationRetention { get; set; } = TimeSpan.FromDays(30);
    public int MaxFailures { get; set; } = 5;
    public TimeSpan RunTimeout { get; set; } = TimeSpan.FromSeconds(120);
    public int MaxWatchRows { get; set; } = 500;
    public int MaxDigestItems { get; set; } = 50;
    public bool RequireCapability { get; set; }

    public KeelScheduleOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["RequireCapability"] is { Length: > 0 } require) RequireCapability = bool.Parse(require);
        if (Read(section, "PollSeconds", 5, 3600) is { } poll) Poll = TimeSpan.FromSeconds(poll);
        if (Read(section, "BatchSize", 1, 500) is { } batch) BatchSize = (int)batch;
        if (Read(section, "MaxPerUser", 1, 10_000) is { } perUser) MaxPerUser = (int)perUser;
        if (Read(section, "MaxRecipients", 0, 100) is { } recipients) MaxRecipients = (int)recipients;
        if (Read(section, "MaxFileBytes", 1024, 1024L * 1024 * 1024) is { } bytes) MaxFileBytes = bytes;
        if (Read(section, "FileRetentionHours", 1, 720) is { } hours) FileRetention = TimeSpan.FromHours(hours);
        if (Read(section, "NotificationRetentionDays", 1, 3650) is { } days) NotificationRetention = TimeSpan.FromDays(days);
        if (Read(section, "MaxFailures", 1, 100) is { } failures) MaxFailures = (int)failures;
        if (Read(section, "RunTimeoutSeconds", 5, 3600) is { } timeout) RunTimeout = TimeSpan.FromSeconds(timeout);
        if (Read(section, "MaxWatchRows", 1, 5000) is { } rows) MaxWatchRows = (int)rows;
        if (Read(section, "MaxDigestItems", 1, 500) is { } items) MaxDigestItems = (int)items;
        return this;
    }

    internal static long? Read(IConfiguration section, string key, long min, long max)
    {
        if (section[key] is not { Length: > 0 } text) return null;
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max
            ? v : throw new InvalidOperationException($"{SectionPath(section)}:{key} must be a whole number from {min} to {max} (got '{text}').");
    }

    private static string SectionPath(IConfiguration section) => section is IConfigurationSection s ? s.Path : "Keel";
}

/// <summary>
/// Outgoing e-mail (<c>Keel:Mail:*</c>) of the built-in <see cref="IKeelMailSender"/>: <c>From</c> (address, required for any delivery),
/// <c>FromName</c>; either <c>PickupDirectory</c> (development: every message is written there as an <c>.eml</c> file, nothing is sent) or
/// <c>Host</c>, <c>Port</c> (587), <c>EnableSsl</c> (true: STARTTLS), <c>UserName</c> / <c>Password</c> (SMTP AUTH) and <c>TimeoutSeconds</c> (30).
/// Without <c>From</c> and one of the two, e-mail is off (notifications stay in-app). Hosts replace the sender by registering their own
/// <see cref="IKeelMailSender"/>.
/// </summary>
public sealed class KeelMailOptions
{
    public string? From { get; set; }
    public string? FromName { get; set; }
    public string? PickupDirectory { get; set; }
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Is the built-in sender configured?</summary>
    public bool IsConfigured => From is { Length: > 0 } && (PickupDirectory is { Length: > 0 } || Host is { Length: > 0 });

    public KeelMailOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        From = section["From"] is { Length: > 0 } from ? from : From;
        FromName = section["FromName"] is { Length: > 0 } name ? name : FromName;
        PickupDirectory = section["PickupDirectory"] is { Length: > 0 } pickup ? pickup : PickupDirectory;
        Host = section["Host"] is { Length: > 0 } host ? host : Host;
        UserName = section["UserName"] is { Length: > 0 } user ? user : UserName;
        Password = section["Password"] is { Length: > 0 } password ? password : Password;
        if (section["EnableSsl"] is { Length: > 0 } ssl) EnableSsl = bool.Parse(ssl);
        if (KeelScheduleOptions.Read(section, "Port", 1, 65535) is { } port) Port = (int)port;
        if (KeelScheduleOptions.Read(section, "TimeoutSeconds", 1, 600) is { } timeout) Timeout = TimeSpan.FromSeconds(timeout);
        if (From is not null && !System.Net.Mail.MailAddress.TryCreate(From, out _))
            throw new InvalidOperationException($"Keel:Mail:From '{From}' is not an e-mail address.");
        return this;
    }
}
