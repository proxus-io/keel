using System.Text;
using Keel.AspNetCore.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Keel.AspNetCore.Tests;

public sealed class AuthTests(ApiFixture api)
{
    private static readonly Guid User = Guid.CreateVersion7(), TenantId = Guid.CreateVersion7();

    private string Token(Dictionary<string, object> claims, string? key = null, string? issuer = null, string? audience = null,
        DateTime? expires = null)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer ?? api.Auth.DevIssuer,
            Audience = audience ?? ApiFixture.Audience,
            IssuedAt = now.AddMinutes(-1),
            NotBefore = now.AddMinutes(-1),
            Expires = expires ?? now.AddMinutes(10),
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key ?? ApiFixture.SigningKey)),
                SecurityAlgorithms.HmacSha256),
        });
    }

    private static Dictionary<string, object> Claims(string roles = "Manager") => new()
    {
        ["sub"] = User.ToString(),
        ["tenant_id"] = TenantId.ToString(),
        ["roles"] = roles.Split(',').ToList(),
    };

    private async Task<HttpResponseMessage> Meta(string? token)
    {
        var client = api.Anonymous();
        if (token is not null) client.DefaultRequestHeaders.Authorization = Http.Bearer(token);
        return await client.GetAsync("/api/meta");
    }

    [Fact]
    public async Task Health_IsAnonymous()
    {
        var json = await (await api.Anonymous().GetAsync("/health")).Json();
        Assert.Equal("ok", json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task NoToken_401_WithChallenge()
    {
        var response = await Meta(null);
        await response.Problem(HttpStatusCode.Unauthorized);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("wrong-audience")]
    [InlineData("wrong-issuer")]
    [InlineData("expired")]
    [InlineData("garbage")]
    public async Task InvalidTokens_401(string kind)
    {
        var token = kind switch
        {
            "wrong-key" => Token(Claims(), key: "another-signing-key-0123456789abcdefgh"),
            "wrong-audience" => Token(Claims(), audience: "someone-else"),
            "wrong-issuer" => Token(Claims(), issuer: "evil"),          // routed to the OIDC scheme, which has no such issuer/keys
            "expired" => Token(Claims(), expires: DateTime.UtcNow.AddMinutes(-5)),
            _ => "abc.def.ghi",
        };
        await (await Meta(token)).Problem(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("sub")]
    [InlineData("tenant_id")]
    public async Task MissingOrInvalidUserOrTenantClaim_401(string claim)
    {
        var claims = Claims();
        claims.Remove(claim);
        Assert.Contains("user id or tenant", await (await Meta(Token(claims))).Problem(HttpStatusCode.Unauthorized));
        claims[claim] = "not-a-guid";
        await (await Meta(Token(claims))).Problem(HttpStatusCode.Unauthorized);
        claims[claim] = Guid.Empty.ToString();
        await (await Meta(Token(claims))).Problem(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task KeycloakRealmAccessRoles_AreMapped()
    {
        var claims = Claims();
        claims.Remove("roles");
        claims["realm_access"] = new Dictionary<string, object> { ["roles"] = new List<string> { "Sales", "offline_access" } };
        var json = await (await Meta(Token(claims))).Json();
        Assert.Equal(["Sales"], json.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task UnknownRoles_GrantNothing()
    {
        var json = await (await Meta(Token(Claims("Root,Superuser")))).Json();
        Assert.Empty(json.GetProperty("roles").EnumerateArray());
        Assert.Empty(json.GetProperty("entities").EnumerateArray());
        Assert.Empty(json.GetProperty("navigation").EnumerateArray());
    }

    [Fact]
    public async Task DevTokens_AreRefusedInProduction()
    {
        await using var production = api.Factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        // Since the schema check runs as a hosted service, Keel's options are resolved at host start: the host refuses to start.
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            var client = production.CreateClient();
            client.DefaultRequestHeaders.Authorization = Http.Bearer(Token(Claims()));
            await client.GetAsync("/api/meta");
        });
        Assert.Contains("must not be configured in the Production environment", error.Message);
    }

    /// <summary>Security review http-4: development tokens only in Development, or with the explicit <c>Keel:Auth:AllowDevTokens</c>
    /// opt-in (test hosts); any other environment (e.g. Staging) refuses to start.</summary>
    [Fact]
    public async Task DevTokens_OutsideDevelopment_NeedTheExplicitOptIn()
    {
        await using var staging = api.Factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Staging");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?> { ["Keel:Auth:AllowDevTokens"] = "false" }));
        });
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            var client = staging.CreateClient();
            client.DefaultRequestHeaders.Authorization = Http.Bearer(Token(Claims()));
            await client.GetAsync("/api/meta");
        });
        Assert.Contains("Keel:Auth:AllowDevTokens", error.Message);
        // The test host itself runs as "Testing" with the opt-in and still accepts development tokens.
        await (await Meta(Token(Claims()))).Json();
    }

    [Fact]
    public void DevTokenCommand_PrintsAValidToken()
    {
        var output = new StringWriter();
        Assert.Equal(0, KeelDevTokens.Run(["keel", "dev-token", "--user", User.ToString(), "--tenant", TenantId.ToString(), "--roles", "Sales,Viewer"],
            api.Auth, output));
        var token = new JsonWebToken(output.ToString().Trim());
        Assert.Equal(User.ToString(), token.Subject);
        Assert.Equal(TenantId.ToString(), token.GetClaim("tenant_id").Value);
        Assert.Equal(["Sales", "Viewer"], token.Claims.Where(c => c.Type == "roles").Select(c => c.Value));
        Assert.Equal(1, KeelDevTokens.Run(["keel", "dev-token", "--user", "x"], api.Auth, new StringWriter()));
        Assert.Equal(-1, KeelDevTokens.Run(["keel", "seed"], api.Auth, new StringWriter()));
    }
}
