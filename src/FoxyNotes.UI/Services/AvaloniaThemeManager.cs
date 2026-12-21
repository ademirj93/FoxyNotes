using Avalonia;
using Avalonia.Styling;
using FoxyNotes.Application.Models;

namespace FoxyNotes.UI.Services;

public sealed class AvaloniaThemeManager : IThemeManager
{
    public void ApplyTheme(AppThemeMode mode)
    {
        if (global::Avalonia.Application.Current is null)
        {
            return;
        }

        global::Avalonia.Application.Current.RequestedThemeVariant = mode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }
}
