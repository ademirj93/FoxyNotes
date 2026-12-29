using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Services;
using FoxyNotes.Infrastructure.Persistence;
using FoxyNotes.Infrastructure.Persistence.Repositories;
using FoxyNotes.Infrastructure.Security;
using FoxyNotes.Infrastructure.Services;
using FoxyNotes.Infrastructure.Storage;
using FoxyNotes.Infrastructure.Updates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FoxyNotes.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        LocalStorageOptions? storageOptions = null,
        AppUpdateOptions? updateOptions = null)
    {
        var pathProvider = new LocalStoragePathProvider(storageOptions);
        services.AddSingleton(pathProvider);
        services.AddSingleton<IStoragePathProvider>(pathProvider);
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<IAppInitializer, SqliteAppInitializer>();
        services.AddSingleton(updateOptions ?? new AppUpdateOptions());

        services.AddDbContext<FoxyNotesDbContext>(options =>
        {
            options.UseSqlite($"Data Source={pathProvider.DatabaseFilePath};Pooling=True");
        });

        services.AddScoped<INoteRepository, NoteRepository>();
        services.AddScoped<INotebookRepository, NotebookRepository>();
        services.AddScoped<ITagRepository, TagRepository>();
        services.AddScoped<IAttachmentRepository, AttachmentRepository>();
        services.AddScoped<IPreferenceRepository, PreferenceRepository>();
        services.AddSingleton<IAttachmentStorage, LocalAttachmentStorage>();
        services.TryAddSingleton<IPdfPageRenderer, UnsupportedPdfPageRenderer>();
        services.AddSingleton<ISecureCredentialStore, OsProtectedCredentialStore>();
        services.AddScoped<IDataPortabilityService, LocalDataPortabilityService>();
        services.AddScoped<IUpdateService, HttpUpdateService>();

        return services;
    }
}
