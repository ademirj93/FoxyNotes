using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;

namespace FoxyNotes.UI.ViewModels;

public sealed partial class CloudMigrationDialogViewModel : ViewModelBase
{
    public CloudMigrationDialogViewModel(CloudMigrationInspectionDto inspection)
    {
        ProviderName = inspection.Provider switch
        {
            CloudProviderKind.GoogleDrive => "Google Drive",
            CloudProviderKind.Dropbox => "Dropbox",
            CloudProviderKind.OneDrive => "Microsoft OneDrive",
            _ => inspection.Provider.ToString()
        };

        HasRemoteWorkspace = inspection.HasRemoteWorkspace;
        LocalSummaryText =
            $"{inspection.LocalNotebooksCount} caderno(s), {inspection.LocalNotesCount} nota(s), {inspection.LocalTagsCount} tag(s), {inspection.LocalAttachmentsCount} anexo(s)";

        SelectedStrategy = inspection.HasRemoteWorkspace
            ? CloudMigrationStrategy.MergeLocalAndRemote
            : CloudMigrationStrategy.MigrateLocalToEmptyCloud;
    }

    public string ProviderName { get; }
    public bool HasRemoteWorkspace { get; }
    public string LocalSummaryText { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private CloudMigrationStrategy _selectedStrategy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _isReplaceExplicitlyConfirmed;

    public bool IsScenarioA => !HasRemoteWorkspace;
    public bool IsScenarioB => HasRemoteWorkspace;

    public bool IsMergeMode => SelectedStrategy == CloudMigrationStrategy.MergeLocalAndRemote;
    public bool IsReplaceMode => SelectedStrategy == CloudMigrationStrategy.ReplaceLocalWithCloud;

    public string ConfirmButtonText => HasRemoteWorkspace
        ? (IsReplaceMode ? "Substituir estrutura local" : "Sincronizar e mesclar")
        : "Migrar dados e iniciar sincronização";

    public event Action<CloudMigrationStrategy?>? CloseRequested;

    partial void OnSelectedStrategyChanged(CloudMigrationStrategy value)
    {
        OnPropertyChanged(nameof(IsMergeMode));
        OnPropertyChanged(nameof(IsReplaceMode));
        OnPropertyChanged(nameof(ConfirmButtonText));
    }

    [RelayCommand]
    private void ChooseMergeMode() => SelectedStrategy = CloudMigrationStrategy.MergeLocalAndRemote;

    [RelayCommand]
    private void ChooseReplaceMode() => SelectedStrategy = CloudMigrationStrategy.ReplaceLocalWithCloud;

    private bool CanConfirm() =>
        !HasRemoteWorkspace
        || SelectedStrategy == CloudMigrationStrategy.MergeLocalAndRemote
        || IsReplaceExplicitlyConfirmed;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(SelectedStrategy);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
