using FoxyNotes.Application.Abstractions;
using FoxyNotes.UI.Services;
using FoxyNotes.UI.ViewModels;
using FoxyNotes.UI.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FoxyNotes.UI;

public static class DependencyInjection
{
    public static IServiceCollection AddUI(this IServiceCollection services)
    {
        services.AddSingleton<IThemeManager, AvaloniaThemeManager>();
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.TryAddSingleton<IBrowserAuthLauncher, SystemBrowserAuthLauncher>();
        services.AddSingleton<AvaloniaFileLauncher>();
        services.TryAddSingleton<IFileLauncher>(sp => sp.GetRequiredService<AvaloniaFileLauncher>());
        services.AddSingleton<DesktopShareContentService>();
        services.TryAddSingleton<IShareContentService>(sp => sp.GetRequiredService<DesktopShareContentService>());
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<NoteEditorViewModel>();
        services.AddTransient<MainShellViewModel>();
        services.AddTransient<MobileShellViewModel>();
        services.AddTransient<MainWindow>();
        services.AddTransient<MobileShellView>();
        return services;
    }
}
