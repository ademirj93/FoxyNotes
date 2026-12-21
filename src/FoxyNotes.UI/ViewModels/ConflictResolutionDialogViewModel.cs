using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.ViewModels;

public sealed partial class ConflictItemViewModel : ViewModelBase
{
    private readonly Func<Guid, ConflictResolutionChoice, Task> _resolveCallback;

    public ConflictItemViewModel(
        SyncConflictDetailDto dto,
        Func<Guid, ConflictResolutionChoice, Task> resolveCallback)
    {
        _resolveCallback = resolveCallback;
        ConflictId = dto.ConflictId;
        EntityType = dto.EntityType;
        Title = dto.Title;
        LocalPreview = dto.LocalPreview;
        RemotePreview = dto.RemotePreview;
        VersionBadgeText = $"Local v{dto.LocalVersion} • Nuvem v{dto.RemoteVersion}";
        DetectedAtText = $"Detectado em {dto.DetectedAt.ToLocalTime():dd/MM/yyyy HH:mm}";
    }

    public Guid ConflictId { get; }
    public string EntityType { get; }
    public string Title { get; }
    public string LocalPreview { get; }
    public string RemotePreview { get; }
    public string VersionBadgeText { get; }
    public string DetectedAtText { get; }

    [RelayCommand]
    private Task KeepLocalAsync() => _resolveCallback(ConflictId, ConflictResolutionChoice.KeepLocal);

    [RelayCommand]
    private Task KeepRemoteAsync() => _resolveCallback(ConflictId, ConflictResolutionChoice.KeepRemote);

    [RelayCommand]
    private Task KeepBothAsync() => _resolveCallback(ConflictId, ConflictResolutionChoice.KeepBothDuplicateLocal);
}

public sealed partial class ConflictResolutionDialogViewModel : ViewModelBase
{
    private readonly IServiceScopeFactory _scopeFactory;

    public ConflictResolutionDialogViewModel(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public ObservableCollection<ConflictItemViewModel> Conflicts { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    public bool HasNoConflicts => Conflicts.Count == 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasResolvedAny { get; private set; }

    public event Action<bool>? CloseRequested;

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISyncService? syncService = scope.ServiceProvider.GetService<ISyncService>();
        if (syncService is null)
        {
            return;
        }

        IReadOnlyList<SyncConflictDetailDto> list = await syncService.GetPendingConflictsAsync(ct);
        Conflicts.Clear();
        foreach (SyncConflictDetailDto item in list)
        {
            Conflicts.Add(new ConflictItemViewModel(item, ResolveSingleAsync));
        }
        OnPropertyChanged(nameof(HasNoConflicts));
    }

    private async Task ResolveSingleAsync(Guid conflictId, ConflictResolutionChoice choice)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ISyncService syncService = scope.ServiceProvider.GetRequiredService<ISyncService>();
            await syncService.ResolveConflictAsync(conflictId, choice);
            HasResolvedAny = true;

            ConflictItemViewModel? resolved = Conflicts.FirstOrDefault(c => c.ConflictId == conflictId);
            if (resolved is not null)
            {
                Conflicts.Remove(resolved);
            }
            OnPropertyChanged(nameof(HasNoConflicts));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Falha ao resolver conflito: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(HasResolvedAny);
}
