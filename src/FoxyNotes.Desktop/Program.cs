using Avalonia;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.CloudProviders;
using FoxyNotes.Desktop.Services;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Configuration;
using FoxyNotes.Infrastructure.Persistence;
using FoxyNotes.Infrastructure.Updates;
using FoxyNotes.Sync;
using FoxyNotes.UI;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ServiceProvider serviceProvider = BuildServiceProvider();

        // Warm up SQLite initialization + EF Core model compilation concurrently while
        // Avalonia builds styles and MainWindow on the UI thread.
        _ = Task.Run(async () =>
        {
            try
            {
                await serviceProvider.GetRequiredService<IAppInitializer>().InitializeAsync().ConfigureAwait(false);
                await using AsyncServiceScope scope = serviceProvider.CreateAsyncScope();
                _ = scope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>().Model;
            }
            catch
            {
            }
        });

        try
        {
            BuildAvaloniaApp(serviceProvider).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            try
            {
                serviceProvider.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                SqliteConnection.ClearAllPools();
            }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => BuildAvaloniaApp(BuildServiceProvider());

    private static AppBuilder BuildAvaloniaApp(IServiceProvider serviceProvider)
    {
        AppBuilder builder = AppBuilder.Configure(() => new App { Services = serviceProvider })
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.Software],
                CompositionMode = [Win32CompositionMode.RedirectionSurface]
            })
            .With(new X11PlatformOptions
            {
                RenderingMode = [X11RenderingMode.Software, X11RenderingMode.Glx]
            })
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = 16 * 1024 * 1024
            });

#if DEBUG
        builder = builder.LogToTrace();
#endif
        return builder;
    }

    private static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
#if DEBUG
            builder.AddConsole();
            builder.SetMinimumLevel(LogLevel.Information);
#else
            builder.SetMinimumLevel(LogLevel.Warning);
#endif
            builder.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        });

        (AppUpdateOptions updateOptions, CloudOAuthOptions oauthOptions) = FoxyNotesDeploymentConfigLoader.Load();

        services.AddApplication();
        services.AddSingleton<IPdfPageRenderer, PdfiumPageRenderer>();
        services.AddInfrastructure(updateOptions: updateOptions);
        services.AddCloudProviders(oauthOptions);
        services.AddSync();
        services.AddUI();

        return services.BuildServiceProvider();
    }
}
