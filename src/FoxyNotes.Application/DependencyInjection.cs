using FoxyNotes.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<INoteService, NoteService>();
        services.AddScoped<INotebookService, NotebookService>();
        services.AddScoped<ITagService, TagService>();
        services.AddScoped<IAttachmentService, AttachmentService>();
        services.AddScoped<ISettingsService, SettingsService>();
        return services;
    }
}
