using FoxyNotes.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.Sync;

public static class DependencyInjection
{
    public static IServiceCollection AddSync(this IServiceCollection services)
    {
        services.AddSingleton<ISyncService, SyncEngine>();
        return services;
    }
}
