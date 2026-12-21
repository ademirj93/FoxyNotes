using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;

namespace FoxyNotes.Application.Services;

public interface ISettingsService
{
    Task<AppThemeMode> GetThemeModeAsync(CancellationToken ct = default);
    Task SetThemeModeAsync(AppThemeMode mode, CancellationToken ct = default);

    Task<NotesViewMode> GetNotesViewModeAsync(CancellationToken ct = default);
    Task SetNotesViewModeAsync(NotesViewMode viewMode, CancellationToken ct = default);

    Task<bool> GetSidebarCollapsedAsync(CancellationToken ct = default);
    Task SetSidebarCollapsedAsync(bool isCollapsed, CancellationToken ct = default);

    StorageInfoDto GetStorageInfo();
}

public sealed class SettingsService : ISettingsService
{
    private const string ThemeKey = "ui.theme";
    private const string ViewModeKey = "ui.notes_view_mode";
    private const string SidebarCollapsedKey = "ui.sidebar_collapsed";

    private readonly IPreferenceRepository _preferenceRepository;
    private readonly IStoragePathProvider _storagePathProvider;
    private readonly IDateTimeProvider _clock;

    public SettingsService(
        IPreferenceRepository preferenceRepository,
        IStoragePathProvider storagePathProvider,
        IDateTimeProvider clock)
    {
        _preferenceRepository = preferenceRepository;
        _storagePathProvider = storagePathProvider;
        _clock = clock;
    }

    public async Task<AppThemeMode> GetThemeModeAsync(CancellationToken ct = default) =>
        ParseEnum(await _preferenceRepository.GetValueAsync(ThemeKey, ct).ConfigureAwait(false), AppThemeMode.System);

    public Task SetThemeModeAsync(AppThemeMode mode, CancellationToken ct = default) =>
        _preferenceRepository.SetValueAsync(ThemeKey, mode.ToString(), _clock.UtcNow, ct);

    public async Task<NotesViewMode> GetNotesViewModeAsync(CancellationToken ct = default) =>
        ParseEnum(await _preferenceRepository.GetValueAsync(ViewModeKey, ct).ConfigureAwait(false), NotesViewMode.DetailedList);

    public Task SetNotesViewModeAsync(NotesViewMode viewMode, CancellationToken ct = default) =>
        _preferenceRepository.SetValueAsync(ViewModeKey, viewMode.ToString(), _clock.UtcNow, ct);

    public async Task<bool> GetSidebarCollapsedAsync(CancellationToken ct = default)
    {
        string? raw = await _preferenceRepository.GetValueAsync(SidebarCollapsedKey, ct).ConfigureAwait(false);
        return bool.TryParse(raw, out bool parsed) && parsed;
    }

    public Task SetSidebarCollapsedAsync(bool isCollapsed, CancellationToken ct = default) =>
        _preferenceRepository.SetValueAsync(SidebarCollapsedKey, isCollapsed.ToString(), _clock.UtcNow, ct);

    public StorageInfoDto GetStorageInfo() => new(
        _storagePathProvider.DataRootDirectory,
        _storagePathProvider.DatabaseFilePath,
        _storagePathProvider.CalculateLocalStorageBytes());

    private static TEnum ParseEnum<TEnum>(string? raw, TEnum fallback) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(raw, ignoreCase: true, out TEnum parsed) ? parsed : fallback;
}
