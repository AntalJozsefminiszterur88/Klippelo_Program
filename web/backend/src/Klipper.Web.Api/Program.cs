using Klipper.Infrastructure.Composition;
using Klipper.Web.Api.Endpoints;
using Klipper.Web.Api.Options;
using Klipper.Web.Api.Services;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddCors(options =>
{
    options.AddPolicy("WebUi", policy =>
    {
        policy
            .WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

builder.Services.Configure<WebUiOptions>(
    builder.Configuration.GetSection(WebUiOptions.SectionName));

builder.Services.AddKlipperInfrastructure();
builder.Services.AddSingleton<SourceRootChangeMonitor>();
builder.Services.AddHostedService<SourceRootChangeMonitorHostedService>();
builder.Services.AddScoped<ClipCatalog>();
builder.Services.AddScoped<WorkspaceQueryService>();
builder.Services.AddScoped<ClipEditingService>();
builder.Services.AddScoped<ClipExportWorkflow>();
builder.Services.AddScoped<ClipMetadataSyncService>();
builder.Services.AddScoped<ClipWorkspaceService>();
builder.Services.AddSingleton<ClientPresenceTracker>();
builder.Services.AddSingleton<ExportProgressTracker>();
builder.Services.AddSingleton<WorkspaceOperationCoordinator>();
builder.Services.AddHostedService<IdleShutdownHostedService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseCors("WebUi");

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");
api.MapWorkspaceEndpoints();
api.MapMediaEndpoints();
api.MapSystemEndpoints();

var indexPath = Path.Combine(app.Environment.WebRootPath ?? string.Empty, "index.html");
if (File.Exists(indexPath))
{
    app.MapFallbackToFile("index.html");
}

app.Lifetime.ApplicationStarted.Register(() =>
{
    if (app.Environment.IsEnvironment("Testing"))
    {
        return;
    }

    var options = app.Services.GetRequiredService<IOptions<WebUiOptions>>().Value;
    if (!options.OpenBrowserOnStartup)
    {
        return;
    }

    var launchUrl = app.Urls
        .Where(url => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        .FirstOrDefault();

    BrowserLauncher.TryOpen(launchUrl);
});

app.Run();

public partial class Program;
