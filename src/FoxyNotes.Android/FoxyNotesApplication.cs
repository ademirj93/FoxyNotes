using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using FoxyNotes.Android.Services;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.CloudProviders;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Configuration;
using FoxyNotes.Infrastructure.Updates;
using FoxyNotes.Sync;
using FoxyNotes.UI;
using FoxyNotes.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Android;

[Application]
public sealed class FoxyNotesApplication : AvaloniaAndroidApplication<App>
{
    public static IServiceProvider? SharedServices { get; private set; }

    public FoxyNotesApplication(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        SharedServices ??= BuildAndroidServices();
        return base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .AfterSetup(args =>
            {
                if (args.Instance is App app)
                {
                    app.Services = SharedServices;
                }
            });
    }

    private static ServiceProvider BuildAndroidServices()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information));

        (AppUpdateOptions updateOptions, CloudOAuthOptions oauthOptions) = FoxyNotesDeploymentConfigLoader.Load();

        services.AddApplication();
        services.AddSingleton<IPdfPageRenderer, AndroidPdfPageRenderer>();
        services.AddSingleton<IFileLauncher, AndroidFileLauncher>();
        services.AddInfrastructure(updateOptions: updateOptions);
        services.AddCloudProviders(oauthOptions);
        services.AddSync();
        services.AddSingleton<IShareContentService, AndroidShareContentService>();
        services.AddUI();

        return services.BuildServiceProvider();
    }
}
