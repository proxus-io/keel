using DemoCenter.Host;
using Keel.AspNetCore;
using Keel.Generated;

[assembly: Keel.KeelHost]

// `keel ...` commands (emit, migrate, ch apply, bootstrap-roles, dev-token, demo seed) run instead of the web host.
var isCommand = args is ["keel", ..];
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    Args = isCommand ? [] : args,
    ContentRootPath = AppContext.BaseDirectory,
    // `keel dev` / `keel doctor` read appsettings.Development.json (Keel:Dev) unless an environment was chosen explicitly.
    EnvironmentName = Keel.Tooling.KeelCommands.DevEnvironmentName(args),
});
if (await HostCommands.TryRunAsync(args, builder.Configuration)) return;

builder.Services.AddKeel(options => options.Modules = KeelModules.All);
// Live telemetry: machine signals every second through the ingest path (Development, Keel:Demo:TelemetrySimulator:Enabled).
TelemetrySimulator.AddTo(builder);
// Natural-language filters: Development uses the offline fake (Keel:Ai:Provider = "fake") unless a Claude API key is configured
// (Keel:Ai:ApiKey or ANTHROPIC_API_KEY), which switches to the real provider. Never outside Development.
if (builder.Environment.IsDevelopment() && string.Equals(builder.Configuration["Keel:Ai:Provider"], "fake", StringComparison.OrdinalIgnoreCase))
{
    if (builder.Configuration["Keel:Ai:ApiKey"] is { Length: > 0 } || builder.Configuration["ANTHROPIC_API_KEY"] is { Length: > 0 })
        builder.Configuration["Keel:Ai:Provider"] = "anthropic";
    else
        builder.Services.AddSingleton<Keel.Runtime.Ai.IKeelAiClient>(new DemoAiClient());
}
var origins = builder.Configuration.GetSection("Keel:Cors:Origins").GetChildren().Select(c => c.Value).OfType<string>().ToArray();
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
    .WithOrigins(origins)
    .AllowAnyHeader()
    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
    .WithExposedHeaders("ETag", "Location", "Content-Disposition")));

var app = builder.Build();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapKeelHealth();
app.MapKeel();
// Persona tokens: Development only (AddKeel accepts Keel:Auth:DevSigningKey only in Development or with Keel:Auth:AllowDevTokens).
if (app.Environment.IsDevelopment()) DemoEndpoints.Map(app);
await app.RunAsync();

/// <summary>Public for WebApplicationFactory-based tests.</summary>
public partial class Program;
