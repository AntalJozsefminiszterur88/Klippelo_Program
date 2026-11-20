using Klipper.Core.Abstractions;
using Klipper.Infrastructure.Export;
using Klipper.Infrastructure.Hashing;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Network;
using Klipper.Infrastructure.Scanning;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;
using Microsoft.Extensions.DependencyInjection;

namespace Klipper.Infrastructure.Composition;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKlipperInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<AppDataPaths>();
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
        services.AddSingleton<IClipAnnotationStore, JsonClipAnnotationStore>();
        services.AddSingleton<IClipBrowserService, FileSystemClipBrowserService>();
        services.AddSingleton<IClipThumbnailService, FfmpegClipThumbnailService>();
        services.AddSingleton<IClipTrimService, FfmpegClipTrimService>();
        services.AddSingleton<IClipTrashService, SystemClipTrashService>();
        services.AddSingleton<IHashService, PartialSha1HashService>();
        services.AddSingleton<KlipperApiAuth>();
        services.AddHttpClient<IServerHashService, ServerHashService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient(ClipUploadService.ClientName, client =>
        {
            client.Timeout = ClipUploadService.UploadTimeout;
        });
        services.AddSingleton<IClipUploadService, ClipUploadService>();
        services.AddSingleton<IClipExportService, FfmpegClipExportService>();

        return services;
    }
}
