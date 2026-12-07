using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Keel.AspNetCore.Tests;

/// <summary>Upload helpers and sample file bytes for the file attachment tests.</summary>
public static class FileTestData
{
    /// <summary>A valid 1×1 PNG.</summary>
    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    public static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");
    public static readonly byte[] Svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>");
    public static readonly byte[] Html = Encoding.UTF8.GetBytes("<html><script>alert(document.cookie)</script></html>");

    public static string UploadUrl(string entity, string member) => $"/api/files?entity={Uri.EscapeDataString(entity)}&member={Uri.EscapeDataString(member)}";
    public static string DownloadUrl(string entity, Guid id, string member, bool inline = false) =>
        $"/api/data/{entity}/{id}/files/{member}" + (inline ? "?inline=1" : "");

    public static Task<HttpResponseMessage> Upload(this HttpClient client, string entity, string member, byte[] bytes, string fileName,
        string contentType = "application/octet-stream")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var request = new HttpRequestMessage(HttpMethod.Post, UploadUrl(entity, member)) { Content = content };
        request.Headers.Add("X-File-Name", Uri.EscapeDataString(fileName));
        return client.SendAsync(request);
    }

    /// <summary>Uploads and returns the new file id (201 asserted).</summary>
    public static async Task<Guid> UploadId(this HttpClient client, string entity, string member, byte[] bytes, string fileName,
        string contentType = "application/octet-stream") =>
        (await (await client.Upload(entity, member, bytes, fileName, contentType)).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>The blob path (<c>{root}/{tenant:N}/{id[..2]}/{id:N}</c>).</summary>
    public static string BlobPath(string root, Guid tenant, Guid file) =>
        Path.Combine(root, tenant.ToString("N"), file.ToString("N")[..2], file.ToString("N"));
}
