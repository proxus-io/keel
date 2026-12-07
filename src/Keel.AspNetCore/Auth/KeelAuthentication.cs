using System.Text;
using Keel.AspNetCore.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Keel.AspNetCore.Auth;

/// <summary>
/// JWT bearer only (ADR-6). The default scheme <see cref="Scheme"/> is a policy scheme that forwards to
/// <see cref="OidcScheme"/> (the configured OpenID Connect authority, e.g. Keycloak) or, when development tokens are enabled
/// and the token's unvalidated <c>iss</c> equals <see cref="KeelAuthOptions.DevIssuer"/>, to <see cref="DevScheme"/>
/// (HS256, <see cref="KeelAuthOptions.DevSigningKey"/>). Both validate signature, issuer, lifetime and (when configured) audience.
/// Inbound claim mapping is off: claim names are exactly the token's (<c>sub</c>, <c>tenant_id</c>, <c>realm_access</c>).
/// </summary>
public static class KeelAuthentication
{
    public const string Scheme = "Keel";
    public const string OidcScheme = "Keel.Oidc";
    public const string DevScheme = "Keel.Dev";
    private const int MaxTokenLength = 16 * 1024;

    internal static void Add(IServiceCollection services)
    {
        services.AddAuthentication(Scheme)
            .AddPolicyScheme(Scheme, "Keel", o => o.ForwardDefaultSelector = SelectScheme)
            .AddJwtBearer(OidcScheme, _ => { })
            .AddJwtBearer(DevScheme, _ => { });
        services.AddOptions<JwtBearerOptions>(OidcScheme).Configure<KeelOptions>((jwt, keel) => ConfigureOidc(jwt, keel.Auth));
        services.AddOptions<JwtBearerOptions>(DevScheme).Configure<KeelOptions>((jwt, keel) => ConfigureDev(jwt, keel.Auth));
        services.AddAuthorization();
    }

    private static void ConfigureOidc(JwtBearerOptions jwt, KeelAuthOptions auth)
    {
        jwt.MapInboundClaims = false;
        jwt.Authority = auth.Authority;
        jwt.RequireHttpsMetadata = auth.RequireHttpsMetadata;
        jwt.Audience = auth.Audience;
        jwt.TokenValidationParameters = Common(auth);
        jwt.Events = Events;
    }

    private static void ConfigureDev(JwtBearerOptions jwt, KeelAuthOptions auth)
    {
        jwt.MapInboundClaims = false;
        jwt.RequireHttpsMetadata = false;
        var parameters = Common(auth);
        parameters.ValidIssuer = auth.DevIssuer;
        parameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
        if (auth.DevTokensEnabled) parameters.IssuerSigningKey = SigningKey(auth);
        jwt.TokenValidationParameters = parameters;
        jwt.Events = Events;
    }

    private static TokenValidationParameters Common(KeelAuthOptions auth) => new()
    {
        ValidateIssuer = true,
        ValidateAudience = auth.Audience is not null,
        ValidAudience = auth.Audience,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ClockSkew = auth.ClockSkew,
        NameClaimType = auth.UserNameClaim,
        RoleClaimType = "roles",
    };

    internal static SymmetricSecurityKey SigningKey(KeelAuthOptions auth)
    {
        var bytes = Encoding.UTF8.GetBytes(auth.DevSigningKey ?? "");
        if (bytes.Length < 32) throw new InvalidOperationException("Keel:Auth:DevSigningKey must be at least 32 bytes.");
        return new SymmetricSecurityKey(bytes);
    }

    private static string SelectScheme(HttpContext context)
    {
        var auth = context.RequestServices.GetRequiredService<KeelOptions>().Auth;
        if (!auth.DevTokensEnabled) return OidcScheme;
        string? header = context.Request.Headers.Authorization;
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return OidcScheme;
        var token = header.AsSpan(7).Trim();
        if (token.Length is 0 or > MaxTokenLength) return OidcScheme;
        try
        {
            return string.Equals(new JsonWebToken(token.ToString()).Issuer, auth.DevIssuer, StringComparison.Ordinal) ? DevScheme : OidcScheme;
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException)
        {
            return OidcScheme; // malformed: let the regular handler reject it
        }
    }

    private static readonly JwtBearerEvents Events = new()
    {
        OnChallenge = async context =>
        {
            context.HandleResponse();
            context.Response.Headers.WWWAuthenticate = context.AuthenticateFailure is null ? "Bearer" : "Bearer error=\"invalid_token\"";
            await KeelProblem.WriteAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "A valid bearer token is required.");
        },
        OnForbidden = context => KeelProblem.WriteAsync(context.HttpContext, StatusCodes.Status403Forbidden, "Forbidden."),
    };
}
