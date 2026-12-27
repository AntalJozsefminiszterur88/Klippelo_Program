using Klipper.Infrastructure.Composition;
using Klipper.Infrastructure.Medal;
using Klipper.Infrastructure.ObsSorter;
using Klipper.Infrastructure.Settings;
using Klipper.Web.Api.Endpoints;
using Klipper.Web.Api.Options;
using Klipper.Web.Api.Services;
using Microsoft.Extensions.Options;

var appOptions = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot"))
    ? new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory }
    : new WebApplicationOptions { Args = args };
var builder = WebApplication.CreateBuilder(appOptions);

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
builder.Services.AddSingleton<IActiveWindowDetector, PlatformActiveWindowDetector>();
builder.Services.AddSingleton<ObsClipSorterHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ObsClipSorterHostedService>());
builder.Services.AddSingleton<DesktopAlertService>();
builder.Services.AddSingleton<ObsProcessRestarter>();
builder.Services.AddSingleton<ObsHealthMonitorHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ObsHealthMonitorHostedService>());
builder.Services.AddSingleton<PipeWireMicResumeGuardHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PipeWireMicResumeGuardHostedService>());
builder.Services.AddSingleton<BuiltInCaptureHostedService>();
builder.Services.AddSingleton<Klipper.Infrastructure.Capture.ICaptureEngine>(
    sp => sp.GetRequiredService<BuiltInCaptureHostedService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<BuiltInCaptureHostedService>());
builder.Services.AddSingleton<MedalClipMetadataReader>();
builder.Services.AddHttpClient(AppUpdateService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(120);
});
builder.Services.AddHttpClient(FfmpegInstallerService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromMinutes(10);
});
builder.Services.AddHttpClient(ServerTagService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddSingleton<ServerTagService>();
builder.Services.AddScoped<UploaderProfileService>();
builder.Services.AddSingleton<AppUpdateService>();
builder.Services.AddSingleton<FfmpegInstallerService>();
builder.Services.AddSingleton<AutostartService>();
builder.Services.AddSingleton<FolderPickerService>();
builder.Services.AddSingleton<SourceRootChangeMonitor>();
builder.Services.AddHostedService<SourceRootChangeMonitorHostedService>();
builder.Services.AddScoped<ClipCatalog>();
builder.Services.AddScoped<WorkspaceQueryService>();
builder.Services.AddScoped<ClipEditingService>();
builder.Services.AddSingleton<ClipSubjectLearningStore>();
builder.Services.AddSingleton<Klipper.Infrastructure.Media.ClipMergeMediaService>();
builder.Services.AddSingleton<MergeUndoHistory>();
builder.Services.AddSingleton<TrimUndoStore>();
builder.Services.AddScoped<ClipMergeWorkflow>();
builder.Services.AddScoped<ClipExportWorkflow>();
builder.Services.AddScoped<ClipMetadataSyncService>();
builder.Services.AddScoped<ClipWorkspaceService>();
builder.Services.AddSingleton<ClipPreviewService>();
builder.Services.AddSingleton<ClientPresenceTracker>();
builder.Services.AddSingleton<ExportProgressTracker>();
builder.Services.AddSingleton<WorkspaceOperationCoordinator>();
builder.Services.AddHostedService<IdleShutdownHostedService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseCors("WebUi");

// The HTML entry must always be fetched again. Browsers otherwise apply
// heuristic caching based on Last-Modified and can reopen an obsolete UI
// even though the local backend has already been updated.
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        return Task.CompletedTask;
    });
    await next(context);
});

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");
api.MapWorkspaceEndpoints();
api.MapMediaEndpoints();
api.MapSystemEndpoints();
api.MapCaptureEndpoints();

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
