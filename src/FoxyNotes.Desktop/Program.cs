using Avalonia;
using FoxyNotes.Application;
using FoxyNotes.Application.Models;
using FoxyNotes.CloudProviders;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Configuration;
using FoxyNotes.Infrastructure.Updates;
using FoxyNotes.Sync;
using FoxyNotes.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ServiceProvider serviceProvider = BuildServiceProvider();
        try
        {
            BuildAvaloniaApp(serviceProvider).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            serviceProvider.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => BuildAvaloniaApp(BuildServiceProvider());

    private static AppBuilder BuildAvaloniaApp(IServiceProvider serviceProvider) =>
        AppBuilder.Configure(() => new App { Services = serviceProvider })
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.SetMinimumLevel(LogLevel.Information);
        });

        (AppUpdateOptions updateOptions, CloudOAuthOptions oauthOptions) = FoxyNotesDeploymentConfigLoader.Load();

        services.AddApplication();
        services.AddInfrastructure(updateOptions: updateOptions);
        services.AddCloudProviders(oauthOptions);
        services.AddSync();
        services.AddUI();

        return services.BuildServiceProvider();
    }
}
