using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using FoxyNotes.Android.Services;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI;
using FoxyNotes.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.Android;

[Activity(
    Label = "FoxyNotes",
    Theme = "@style/FoxyNotesTheme.NoActionBar",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode,
    WindowSoftInputMode = SoftInput.AdjustResize)]
[IntentFilter(
    new[] { Intent.ActionSend },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "text/plain")]
public sealed class MainActivity : AvaloniaMainActivity
{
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
        IServiceProvider? services = FoxyNotesApplication.SharedServices;
        if (services is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    ISyncService? sync = services.GetService<ISyncService>();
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

#pragma warning disable CS0618, CA1422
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
#pragma warning restore CS0618, CA1422

    private static void TryHandleIncomingShareIntent(Intent? intent)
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

        IServiceProvider? services = FoxyNotesApplication.SharedServices;
        if (services is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using IServiceScope scope = services.CreateScope();
                INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
                string title = string.IsNullOrWhiteSpace(sharedSubject) ? "Nota compartilhada" : sharedSubject;
                await noteService.CreateNoteAsync(null, title, NoteDocument.FromPlainText(sharedText));
            }
            catch
            {
            }
        });
    }
}
