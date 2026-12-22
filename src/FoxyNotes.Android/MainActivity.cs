using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using FoxyNotes.Android.Services;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Configuration;
using FoxyNotes.Infrastructure.Updates;
using FoxyNotes.Sync;
using FoxyNotes.UI;
using FoxyNotes.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Android;

[Activity(
    Label = "FoxyNotes",
    Theme = "@android:style/Theme.Material.Light.NoActionBar",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode,
    WindowSoftInputMode = SoftInput.AdjustResize)]
[IntentFilter(
    new[] { Intent.ActionSend },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "text/plain")]
public sealed class MainActivity : AvaloniaMainActivity<App>
{
    public static IServiceProvider? SharedServices { get; private set; }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        SharedServices ??= BuildAndroidServices();
        return base.CustomizeAppBuilder(builder)
            .AfterSetup(args =>
            {
                if (args.Instance is App app)
                {
                    app.Services = SharedServices;
                }
            });
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AndroidBackgroundSyncJobService.SchedulePeriodicSync(this);
        TryHandleIncomingShareIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        TryHandleIncomingShareIntent(intent);
    }

    protected override void OnPause()
    {
        base.OnPause();
        if (SharedServices is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    ISyncService? sync = SharedServices.GetService<ISyncService>();
                    if (sync is not null && await sync.GetAutoSyncEnabledAsync())
                    {
                        await sync.SynchronizeNowAsync();
                    }
                }
                catch
                {
                }
            });
        }
    }

    [Obsolete("Overridden to support pre-API 33 Android back behavior cleanly.")]
    public override void OnBackPressed()
    {
        if (global::Avalonia.Application.Current is App { ApplicationLifetime: global::Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime single } &&
            single.MainView?.DataContext is MobileShellViewModel mobileVm)
        {
            if (mobileVm.TryHandleSystemBackAsync().GetAwaiter().GetResult())
            {
                return;
            }
        }

        base.OnBackPressed();
    }

    private void TryHandleIncomingShareIntent(Intent? intent)
    {
        if (intent is null || !string.Equals(intent.Action, Intent.ActionSend, StringComparison.Ordinal))
        {
            return;
        }

        string? sharedText = intent.GetStringExtra(Intent.ExtraText);
        string? sharedSubject = intent.GetStringExtra(Intent.ExtraSubject);
        if (string.IsNullOrWhiteSpace(sharedText) && string.IsNullOrWhiteSpace(sharedSubject))
        {
            return;
        }

        if (SharedServices is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using IServiceScope scope = SharedServices.CreateScope();
                INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
                string title = string.IsNullOrWhiteSpace(sharedSubject) ? "Nota compartilhada" : sharedSubject;
                await noteService.CreateNoteAsync(null, title, NoteDocument.FromPlainText(sharedText));
            }
            catch
            {
            }
        });
    }

    private static ServiceProvider BuildAndroidServices()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information));

        (AppUpdateOptions updateOptions, CloudOAuthOptions oauthOptions) = FoxyNotesDeploymentConfigLoader.Load();

        services.AddApplication();
        services.AddInfrastructure(updateOptions: updateOptions);
        services.AddCloudProviders(oauthOptions);
        services.AddSync();
        services.AddSingleton<IShareContentService, AndroidShareContentService>();
        services.AddUI();

        return services.BuildServiceProvider();
    }
}
