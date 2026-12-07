using System.Text;
using Keel.Runtime.Files;

namespace Keel.Runtime.Tests;

/// <summary>File name sanitizing, Content-Disposition encoding, magic-byte sniffing and Accept checks.</summary>
public sealed class FileTests
{
    [Theory]
    [InlineData("..\\..\\evil\u202Egnp.exe", "evilgnp.exe")]           // path and bidi override stripped
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\Users\\x\\Ürün raporu.pdf", "Ürün raporu.pdf")]     // Turkish letters kept
    [InlineData("ğüşöçı İ.txt", "ğüşöçı İ.txt")]
    [InlineData("a\u0000b\u001Fc\u0085d\u200Be.txt", "abcde.txt")]   // C0, C1, zero-width
    [InlineData("\u2066x\u2069.png", "x.png")]                         // isolates
    [InlineData("..", "file")]
    [InlineData(".", "file")]
    [InlineData("   ", "file")]
    [InlineData("", "file")]
    [InlineData(null, "file")]
    [InlineData("dir/", "file")]
    [InlineData("q\"uote<>|:*?.txt", "quote.txt")]
    [InlineData("trailing. . ", "trailing")]
    public void Sanitize_StripsPathsControlAndBidi_KeepsLetters(string? input, string expected) =>
        Assert.Equal(expected, FileNames.Sanitize(input));

    [Fact]
    public void Sanitize_CapsAt255Utf8Bytes_OnACharacterBoundary_KeepingTheExtension()
    {
        var name = new string('ş', 300) + ".pdf";
        var clean = FileNames.Sanitize(name);
        Assert.True(Encoding.UTF8.GetByteCount(clean) <= FileNames.MaxUtf8Bytes);
        Assert.EndsWith("ş.pdf", clean, StringComparison.Ordinal);
        Assert.DoesNotContain('\uFFFD', clean);
    }

    [Fact]
    public void ContentDisposition_HasAsciiFallback_AndRfc5987Utf8()
    {
        Assert.Equal("attachment; filename=\"_r_n raporu.pdf\"; filename*=UTF-8''%C3%9Cr%C3%BCn%20raporu.pdf",
            FileNames.ContentDisposition("Ürün raporu.pdf", inline: false));
        Assert.Equal("inline; filename=\"a.png\"; filename*=UTF-8''a.png", FileNames.ContentDisposition("a.png", inline: true));
        // Header injection is impossible: quotes, CR/LF and ';' never survive unencoded.
        var hostile = FileNames.ContentDisposition("x\"; filename=evil.html\r\nSet-Cookie: a=b;.txt", inline: false);
        Assert.DoesNotContain('\r', hostile);
        Assert.DoesNotContain('\n', hostile);
        Assert.Equal(2, hostile.Count(c => c == '"'));
    }

    public static TheoryData<byte[], string?> Samples => new()
    {
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13], ContentSniffer.Png },
        { [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10], ContentSniffer.Jpeg },
        { "GIF89a\x01\x00"u8.ToArray(), ContentSniffer.Gif },
        { "RIFF\x24\x00\x00\x00WEBPVP8 "u8.ToArray(), ContentSniffer.WebP },
        { "%PDF-1.7\n"u8.ToArray(), ContentSniffer.Pdf },
        { [0x50, 0x4B, 0x03, 0x04, 0x14, 0], ContentSniffer.Zip },
        { "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray(), null },
        { "<!DOCTYPE html><html>"u8.ToArray(), null },
        { [], null },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Sniff_RecognizesMagicBytes_Only(byte[] header, string? expected) => Assert.Equal(expected, ContentSniffer.Sniff(header));

    [Fact]
    public void Resolve_ImageMembersNeedARealRasterImage_OthersFallBackSafely()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var svg = "<svg/>"u8.ToArray();
        var pdf = "%PDF-1.4"u8.ToArray();
        Assert.Equal(ContentSniffer.Png, ContentSniffer.Resolve(png, "application/pdf", [], image: true));
        Assert.Null(ContentSniffer.Resolve(svg, "image/png", [], image: true));       // claimed PNG, is SVG
        Assert.Null(ContentSniffer.Resolve(pdf, "image/jpeg", [], image: true));
        // A PNG renamed .pdf is sniffed as PNG, so a PDF-only member refuses it.
        var stored = ContentSniffer.Resolve(png, "application/pdf", ["application/pdf"], image: false)!;
        Assert.False(ContentSniffer.Accepts(["application/pdf"], stored, "fake.pdf"));
        // Unknown bytes: the client hint only when the member accepts it explicitly; HTML/SVG hints never.
        Assert.Equal("text/csv", ContentSniffer.Resolve("a,b\n"u8, "text/csv; charset=utf-8", ["text/csv"], image: false));
        Assert.Equal(ContentSniffer.OctetStream, ContentSniffer.Resolve("<html>"u8, "text/html", ["text/html"], image: false));
        Assert.Equal(ContentSniffer.OctetStream, ContentSniffer.Resolve(svg, "image/svg+xml", ["image/svg+xml"], image: false));
        Assert.Equal(ContentSniffer.OctetStream, ContentSniffer.Resolve("x"u8, "application/x-thing", [], image: false));
        Assert.True(ContentSniffer.Accepts([".dxf"], ContentSniffer.OctetStream, "plan.DXF"));
        Assert.True(ContentSniffer.Accepts([], ContentSniffer.OctetStream, "any"));
        Assert.False(ContentSniffer.IsRasterImage("image/svg+xml"));
    }

    /// <summary>Security review http-5: a hint naming a type the sniffer recognises is trusted only when the bytes match it.</summary>
    [Fact]
    public void Resolve_NeverTrustsAHintForASniffableTypeTheBytesDoNotHave()
    {
        var html = "<html><script>alert(1)</script>"u8.ToArray();
        Assert.Equal(ContentSniffer.OctetStream, ContentSniffer.Resolve(html, "image/png", ["image/png", ".bin"], image: false)); // before: image/png
        Assert.Equal(ContentSniffer.OctetStream, ContentSniffer.Resolve(html, "application/pdf", ["application/pdf"], image: false));
        Assert.Equal(ContentSniffer.OctetStream, ContentSniffer.Resolve(html, "application/zip", ["application/zip"], image: false));
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.Equal(ContentSniffer.Png, ContentSniffer.Resolve(png, "image/png", ["image/png"], image: false));
        Assert.Equal("text/csv", ContentSniffer.Resolve("a,b\n"u8, "text/csv", ["text/csv"], image: false)); // not sniffable: hint kept
    }

    [Fact]
    public void BlobKey_PathIsBuiltFromGuidsOnly_WithTheTenantFirst()
    {
        var key = new BlobKey(Guid.Parse("11111111-2222-3333-4444-555555555555"), Guid.Parse("abcdef00-0000-0000-0000-000000000001"));
        Assert.Equal("11111111222233334444555555555555/ab/abcdef00000000000000000000000001", key.RelativePath);
    }

    [Fact]
    public void TooLarge_Is413_WithCodeAndInvariantLimit()
    {
        var ex = new KeelFileTooLargeException(2_000_000);
        Assert.Equal((413, "keel.file.tooLarge", "The file exceeds 2000000 bytes."), (ex.StatusCode, ex.Code, ex.Message));
        Assert.Equal("2000000", Assert.Single(ex.Args).Value);
    }
}
