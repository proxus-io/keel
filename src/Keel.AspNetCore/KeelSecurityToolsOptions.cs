using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore;

/// <summary>
/// Administrative security tools (<c>Keel:Security:*</c>): the permission debugger <c>POST /api/security/explain</c>, the role matrix
/// <c>GET /api/security/matrix</c> and the audited, read-only "view as" <c>POST /api/security/view-as</c>. All of them require an
/// administrative role.
/// <list type="bullet">
/// <item><c>Tools</c> (default true): false answers every security endpoint with the same 403 as for non-administrators.</item>
/// <item><c>ViewAsKey</c> (base64, at least 32 bytes; shared by all nodes): HMAC key of view-as tokens. Without it view-as is off
/// (<c>POST view-as</c> ⇒ 404, an <c>X-Keel-View-As</c> header ⇒ 403).</item>
/// <item><c>ViewAsMinutes</c> (default and maximum 30): lifetime of a view-as token.</item>
/// </list>
/// </summary>
public sealed class KeelSecurityToolsOptions
{
    public const int MaxViewAsMinutes = 30;

    public bool Tools { get; set; } = true;

    /// <summary>HMAC-SHA256 key of view-as tokens; null disables view-as.</summary>
    public byte[]? ViewAsKey { get; set; }

    public TimeSpan ViewAsDuration { get; set; } = TimeSpan.FromMinutes(MaxViewAsMinutes);

    /// <summary>Is view-as configured (a key of at least 32 bytes)?</summary>
    public bool ViewAsEnabled => ViewAsKey is { Length: >= 32 };

    public KeelSecurityToolsOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Tools"] is { Length: > 0 } tools) Tools = bool.Parse(tools);
        if (section["ViewAsKey"] is { Length: > 0 } key)
        {
            ViewAsKey = Convert.FromBase64String(key);
            if (ViewAsKey.Length < 32) throw new InvalidOperationException("Keel:Security:ViewAsKey must be at least 32 bytes (base64).");
        }
        if (section["ViewAsMinutes"] is { Length: > 0 } minutes)
            ViewAsDuration = TimeSpan.FromMinutes(Math.Clamp(int.Parse(minutes, CultureInfo.InvariantCulture), 1, MaxViewAsMinutes));
        return this;
    }
}
