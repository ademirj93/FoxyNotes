using Android.App;
using Android.App.Job;
using Android.Content;
using FoxyNotes.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.Android.Services;

[Service(Name = "com.foxynotes.app.BackgroundSyncJobService", Permission = "android.permission.BIND_JOB_SERVICE")]
public sealed class AndroidBackgroundSyncJobService : JobService
{
    private const int PeriodicJobId = 71042;
    private CancellationTokenSource? _jobCts;

    public static void SchedulePeriodicSync(Context context)
    {
        var scheduler = context.GetSystemService(JobSchedulerService) as JobScheduler;
        if (scheduler is null)
        {
            return;
        }

        Java.Lang.Class? serviceClass = Java.Lang.Class.FromType(typeof(AndroidBackgroundSyncJobService));
        if (serviceClass is null)
        {
            return;
        }

        using var component = new ComponentName(context, serviceClass);
        using var builder = new JobInfo.Builder(PeriodicJobId, component);
        builder.SetRequiredNetworkType(NetworkType.Any);
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            builder.SetRequiresBatteryNotLow(true);
        }

        builder.SetPersisted(true);
        builder.SetPeriodic(15 * 60 * 1000L); // Android minimum JobScheduler period: 15 minutes

        using JobInfo? jobInfo = builder.Build();
        if (jobInfo is not null)
        {
            scheduler.Schedule(jobInfo);
        }
    }

    public override bool OnStartJob(JobParameters? jobParams)
    {
        IServiceProvider? services = FoxyNotesApplication.SharedServices;
        if (services is null)
        {
            JobFinished(jobParams, false);
            return false;
        }

        _jobCts?.Cancel();
        _jobCts = new CancellationTokenSource();
        CancellationToken token = _jobCts.Token;

        _ = Task.Run(async () =>
        {
            bool needsReschedule = false;
            try
            {
                ISyncService? syncService = services.GetService<ISyncService>();
                if (syncService is not null && await syncService.GetAutoSyncEnabledAsync(token))
                {
                    await syncService.SynchronizeNowAsync(token);
                }
            }
            catch (OperationCanceledException)
            {
                needsReschedule = true;
            }
            catch
            {
                needsReschedule = true;
            }
            finally
            {
                JobFinished(jobParams, needsReschedule);
            }
        }, token);

        return true;
    }

    public override bool OnStopJob(JobParameters? jobParams)
    {
        _jobCts?.Cancel();
        return true;
    }
}
