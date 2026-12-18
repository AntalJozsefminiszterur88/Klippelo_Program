using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using Avalonia.Markup.Xaml;
using Klipper.App.Services;
using Klipper.App.ViewModels;
using Klipper.App.Views;
using Klipper.Infrastructure.Composition;
using Microsoft.Extensions.DependencyInjection;
using System.Linq;

namespace Klipper.App;

public partial class App : Application
{
    private ServiceProvider? services;

    public static IServiceProvider Services =>
        ((App?)Current)?.services
        ?? throw new InvalidOperationException("Az alkalmazás szolgáltatásai még nem érhetőek el.");

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            DisableAvaloniaDataAnnotationValidation();
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            var serviceCollection = new ServiceCollection();
            serviceCollection.AddKlipperInfrastructure();
            serviceCollection.AddSingleton<MainWindowViewModel>();
            serviceCollection.AddTransient<IVideoPreviewController, MpvVideoPreviewController>();

            services = serviceCollection.BuildServiceProvider();
            desktop.MainWindow = new MainWindow
            {
                DataContext = services.GetRequiredService<MainWindowViewModel>()
            };
            desktop.Exit += (_, _) => services.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void DisableAvaloniaDataAnnotationValidation()
    {
        var dataValidationPluginsToRemove =
            BindingPlugins.DataValidators.OfType<DataAnnotationsValidationPlugin>().ToArray();

        foreach (var plugin in dataValidationPluginsToRemove)
        {
            BindingPlugins.DataValidators.Remove(plugin);
        }
    }
}
