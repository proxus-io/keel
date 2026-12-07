using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(11) Keyset cursors are opaque, signed and bound to entity, filter, sort and tenant.</summary>
public sealed class CursorTests(KeelStack stack)
{
    private const string Body = """{"filter":{"field":"Price","op":"gt","value":0},"sort":[{"field":"Price","desc":true}],"take":5}""";

    private async Task<string> CursorAsync()
    {
        var page = await (await stack.Admin.PostJson(QueryUrl(Product.EntityId), Body)).Json();
        return page.GetProperty("next").GetString()!;
    }

    [Fact]
    public async Task ValidCursor_ContinuesThePage()
    {
        var page = await (await stack.Admin.PostJson(QueryUrl(Product.EntityId), WithAfter(Body, await CursorAsync()))).Json();
        Assert.Equal(5, page.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task TamperedCursor_Is400()
    {
        var cursor = await CursorAsync();
        var bytes = System.Buffers.Text.Base64Url.DecodeFromChars(cursor);
        var rejected = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            var copy = (byte[])bytes.Clone();
            copy[i] ^= 0x01;
            var tampered = System.Buffers.Text.Base64Url.EncodeToString(copy);
            await (await stack.Admin.PostJson(QueryUrl(Product.EntityId), WithAfter(Body, tampered))).Problem(HttpStatusCode.BadRequest);
            rejected++;
        }
        Assert.Equal(bytes.Length, rejected);
        foreach (var junk in new[] { "", "abc", cursor + "A", cursor[..^4], new string('A', 400) })
            await (await stack.Admin.PostJson(QueryUrl(Product.EntityId), WithAfter(Body, junk))).Problem(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("""{"filter":{"field":"Price","op":"gt","value":1},"sort":[{"field":"Price","desc":true}],"take":5}""")]
    [InlineData("""{"sort":[{"field":"Price","desc":true}],"take":5}""")]
    [InlineData("""{"filter":{"field":"Price","op":"gt","value":0},"sort":[{"field":"Price"}],"take":5}""")]
    [InlineData("""{"filter":{"field":"Price","op":"gt","value":0},"sort":[{"field":"Stock","desc":true}],"take":5}""")]
    public async Task Replay_OnADifferentQuery_Is400(string other)
    {
        await (await stack.Admin.PostJson(QueryUrl(Product.EntityId), WithAfter(other, await CursorAsync()))).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Replay_OnAnotherEntityOrTenant_Is400()
    {
        var cursor = await CursorAsync();
        await (await stack.AdminB.PostJson(QueryUrl(Product.EntityId), WithAfter(Body, cursor))).Problem(HttpStatusCode.BadRequest);
        await (await stack.Admin.PostJson(QueryUrl(Customer.EntityId),
            WithAfter("""{"sort":[{"field":"Name","desc":true}],"take":5}""", cursor))).Problem(HttpStatusCode.BadRequest);
        await (await stack.Admin.PostJson(QueryUrl(Product.EntityId), WithAfter("""{"groupBy":"Status"}""", cursor))).Problem(HttpStatusCode.BadRequest);
    }
}

/// <summary>(12) Every API route requires a valid token with a user id and a tenant claim.</summary>
public sealed class AuthTests(KeelStack stack)
{
    private static readonly string[] Routes =
    [
        "GET /api/meta", $"POST /api/data/{Product.EntityId}/query", $"GET /api/data/{Product.EntityId}/lookup",
        $"GET /api/data/{Product.EntityId}/{Guid.Empty}", $"POST /api/data/{Product.EntityId}", $"PATCH /api/data/{Product.EntityId}/{Guid.Empty}",
        $"DELETE /api/data/{Product.EntityId}/{Guid.Empty}", $"POST /api/telemetry/{SensorReading.EntityId}",
        $"POST /api/telemetry/{SensorReading.EntityId}/query",
    ];

    private string Token(Action<Dictionary<string, object>>? edit = null, string? key = null, string? audience = null, DateTime? expires = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = DemoTenants.Admin.ToString(), ["tenant_id"] = DemoTenants.TenantA.ToString(), ["roles"] = new List<string> { "Administrator" },
        };
        edit?.Invoke(claims);
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = stack.Auth.DevIssuer, Audience = audience ?? KeelStack.Audience, Claims = claims,
            IssuedAt = now.AddMinutes(-2), NotBefore = now.AddMinutes(-2), Expires = expires ?? now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key ?? KeelStack.SigningKey)), SecurityAlgorithms.HmacSha256),
        });
    }

    private async Task AllRoutesAre401(string? token)
    {
        foreach (var route in Routes)
        {
            var parts = route.Split(' ');
            using var request = new HttpRequestMessage(new HttpMethod(parts[0]), parts[1]);
            if (parts[0] is "POST" or "PATCH") request.Content = new StringContent(parts[1].Contains("telemetry/") && !parts[1].EndsWith("query") ? "[]" : "{}", Encoding.UTF8, "application/json");
            if (token is not null) request.Headers.Authorization = Bearer(token);
            var response = await stack.Anonymous().SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{route}: {(int)response.StatusCode}");
        }
    }

    private static System.Net.Http.Headers.AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    [Fact]
    public async Task ValidToken_IsAccepted() =>
        Assert.Equal(40, (await stack.Client(DemoTenants.Admin, DemoTenants.TenantA, "Administrator").Ids(Product.EntityId)).Count);

    [Fact]
    public Task NoToken_Is401() => AllRoutesAre401(null);

    [Theory]
    [InlineData("garbage")]
    [InlineData("a.b.c")]
    [InlineData("wrong-key")]
    [InlineData("wrong-audience")]
    [InlineData("expired")]
    [InlineData("alg-none")]
    public Task InvalidToken_Is401(string kind) => AllRoutesAre401(kind switch
    {
        "garbage" => "not-a-jwt",
        "a.b.c" => "a.b.c",
        "wrong-key" => Token(key: "some-other-signing-key-0123456789abcdef"),
        "wrong-audience" => Token(audience: "another-api"),
        "expired" => Token(expires: DateTime.UtcNow.AddMinutes(-5)),
        _ => Unsigned(),
    });

    [Theory]
    [InlineData("tenant_id", null)]
    [InlineData("tenant_id", "not-a-guid")]
    [InlineData("tenant_id", "00000000-0000-0000-0000-000000000000")]
    [InlineData("sub", null)]
    [InlineData("sub", "alice")]
    public Task MissingOrInvalidUserOrTenantClaim_Is401(string claim, string? value) =>
        AllRoutesAre401(Token(c => { if (value is null) c.Remove(claim); else c[claim] = value; }));

    /// <summary>A token with <c>alg: none</c> and the valid claims.</summary>
    private string Unsigned()
    {
        var signed = Token();
        var parts = signed.Split('.');
        var header = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
        return header + "." + parts[1] + ".";
    }
}
