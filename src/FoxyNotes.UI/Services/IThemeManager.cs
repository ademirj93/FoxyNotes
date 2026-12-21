using FoxyNotes.Application.Models;

namespace FoxyNotes.UI.Services;

public interface IThemeManager
{
    void ApplyTheme(AppThemeMode mode);
}
