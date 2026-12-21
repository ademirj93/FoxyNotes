using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FoxyNotes.UI.Views;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI;

public partial class App : global::Avalonia.Application
{
    public IServiceProvider? Services { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Services is not null)
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = Services.GetRequiredService<MainWindow>();
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            {
                singleView.MainView = Services.GetRequiredService<MobileShellView>();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
