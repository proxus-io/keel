using Keel.AspNetCore;
using Keel.Generated;
using Sample.Host;

[assembly: Keel.KeelHost]

// `keel ...` commands (emit, migrate, ch apply, bootstrap-roles, dev-token, seed) run instead of the web host.
var isCommand = args is ["keel", ..];
// Settings (appsettings*.json) are read next to the executable, wherever it is started from.
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    Args = isCommand ? [] : args,
    ContentRootPath = AppContext.BaseDirectory,
    // `keel dev` / `keel doctor` read appsettings.Development.json (Keel:Dev) unless an environment was chosen explicitly.
    EnvironmentName = Keel.Tooling.KeelCommands.DevEnvironmentName(args),
});
if (await HostCommands.TryRunAsync(args, builder.Configuration)) return;

builder.Services.AddKeel(options =>
{
    options.Modules = KeelModules.All;
    // App view layer: a JSON diff over the code views, shipped with the host (parsed strictly at startup).
    options.AddViewLayer("views.app.json", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "views.app.json")));
});
// Outbox consumer (needs ConnectionStrings:KeelDispatcher; without it the dispatcher stays off and events wait in keel.outbox).
builder.Services.AddSingleton<Sample.Inventory.LowStockAlerts>();
builder.Services.AddKeelEventHandler(sp => new Sample.Inventory.LowStockHandler(sp.GetRequiredService<Sample.Inventory.LowStockAlerts>()));
builder.AddKeelOpenTelemetry();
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
await app.RunAsync();

/// <summary>Public for WebApplicationFactory-based tests.</summary>
public partial class Program;
