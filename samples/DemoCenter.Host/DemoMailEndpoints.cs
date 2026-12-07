using System.Text;
using System.Text.Json;
using Keel.AspNetCore;

namespace DemoCenter.Host;

/// <summary>
/// Feature integration.schedules (Development only): the mailbox of <c>Keel:Mail:PickupDirectory</c>. <c>GET /api/demo/mails</c> lists the
/// newest 50 <c>.eml</c> files (<c>[{name,size,createdAt,subject,to}]</c>), <c>GET /api/demo/mails/{name}</c> returns one raw. Signed-in
/// callers only; names are validated (no paths).
/// </summary>
internal static class DemoMailEndpoints
{
    private const int MaxItems = 50;

    public static void Map(WebApplication app, KeelOptions options)
    {
        if (options.Mail.PickupDirectory is not { Length: > 0 } pickup) return;
        var directory = Path.GetFullPath(pickup);
        app.MapGet("/api/demo/mails", http => ListAsync(http, directory)).RequireAuthorization();
        app.MapGet("/api/demo/mails/{name}", http => GetAsync(http, directory)).RequireAuthorization();
    }

    private static async Task ListAsync(HttpContext http, string directory)
    {
        var files = Directory.Exists(directory)
            ? new DirectoryInfo(directory).GetFiles("*.eml").OrderByDescending(f => f.CreationTimeUtc).Take(MaxItems).ToList()
            : [];
        http.Response.ContentType = "application/json";
        http.Response.Headers.CacheControl = "no-store";
        await using var json = new Utf8JsonWriter(http.Response.Body);
        json.WriteStartArray();
        foreach (var f in files)
        {
            var (subject, to) = Headers(f.FullName);
            json.WriteStartObject();
            json.WriteString("name", f.Name);
            json.WriteNumber("size", f.Length);
            json.WriteString("createdAt", f.CreationTimeUtc);
            json.WriteString("subject", subject);
            json.WriteString("to", to);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        await json.FlushAsync(http.RequestAborted);
    }

    private static async Task GetAsync(HttpContext http, string directory)
    {
        var name = http.Request.RouteValues["name"] as string;
        if (name is null || name.Length > 100 || Path.GetFileName(name) != name || !name.EndsWith(".eml", StringComparison.Ordinal)
            || !File.Exists(Path.Combine(directory, name)))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        http.Response.ContentType = "message/rfc822";
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.SendFileAsync(Path.Combine(directory, name), http.RequestAborted);
    }

    /// <summary>Subject and To of the header block (unfolded; RFC 2047 encoded words decoded).</summary>
    private static (string Subject, string To) Headers(string path)
    {
        string subject = "", to = "", current = "";
        foreach (var line in File.ReadLines(path).Take(200))
        {
            if (line.Length == 0) break;
            if (line[0] is ' ' or '\t')
            {
                if (current == "subject") subject += line.TrimStart();
                else if (current == "to") to += " " + line.Trim();
                continue;
            }
            current = "";
            if (line.StartsWith("Subject:", StringComparison.OrdinalIgnoreCase)) { current = "subject"; subject = line[8..].Trim(); }
            else if (line.StartsWith("To:", StringComparison.OrdinalIgnoreCase)) { current = "to"; to = line[3..].Trim(); }
        }
        return (Decode(subject), Decode(to));
    }

    private static string Decode(string value)
    {
        var result = new StringBuilder();
        var i = 0;
        while (i < value.Length)
        {
            var start = value.IndexOf("=?", i, StringComparison.Ordinal);
            var parts = start < 0 ? null : value[(start + 2)..].Split('?', 4);
            var end = start < 0 ? -1 : value.IndexOf("?=", start + 2 + (parts!.Length >= 3 ? parts[0].Length + parts[1].Length + 2 : 0), StringComparison.Ordinal);
            if (start < 0 || end < 0 || parts!.Length < 3)
            {
                result.Append(value, i, value.Length - i);
                break;
            }
            var between = value[i..start];
            if (between.Trim().Length > 0 || result.Length == 0) result.Append(between);
            var charset = parts[0];
            var text = value[(start + 2 + parts[0].Length + parts[1].Length + 2)..end];
            try
            {
                var encoding = Encoding.GetEncoding(charset);
                result.Append(parts[1].ToUpperInvariant() == "B" ? encoding.GetString(Convert.FromBase64String(text)) : QDecode(text, encoding));
            }
            catch (Exception e) when (e is ArgumentException or FormatException)
            {
                result.Append(value, start, end + 2 - start);
            }
            i = end + 2;
        }
        return result.ToString();
    }

    private static string QDecode(string text, Encoding encoding)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '_') bytes.Add((byte)' ');
            else if (text[i] == '=' && i + 2 < text.Length) { bytes.Add(Convert.ToByte(text.Substring(i + 1, 2), 16)); i += 2; }
            else bytes.Add((byte)text[i]);
        }
        return encoding.GetString([.. bytes]);
    }
}
