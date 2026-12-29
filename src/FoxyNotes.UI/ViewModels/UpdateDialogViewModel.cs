using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.ViewModels;

public sealed partial class UpdateDialogViewModel : ViewModelBase
{
    private readonly IServiceScopeFactory _scopeFactory;
    private CancellationTokenSource? _downloadCts;
    private DownloadedUpdatePackageDto? _stagedPackage;

    public UpdateDialogViewModel(IServiceScopeFactory scopeFactory, AvailableUpdateInfoDto update)
    {
        _scopeFactory = scopeFactory;
        Update = update;
        PackageSizeBytes = update.Asset.SizeBytes;
    }

    public AvailableUpdateInfoDto Update { get; }

    public string HeaderTitle => $"Nova versão {Update.LatestVersion} disponível";
    public string VersionComparisonText => $"Versão instalada: {Update.InstalledVersion}  →  Nova versão: {Update.LatestVersion}";
    public string PublishedAtText => $"Publicada em {Update.PublishedAt.ToLocalTime():dd/MM/yyyy HH:mm}";
    public string PlatformText => $"{Update.CurrentPlatform} ({Update.CurrentArchitecture}) • {Update.Asset.PackageFormat}";
    public string ExpectedSha256 => string.IsNullOrWhiteSpace(Update.Asset.Sha256)
        ? "Gerenciado pela Google Play Store"
        : Update.Asset.Sha256;
    public long PackageSizeBytes { get; }
    public bool HasExpectedSize => PackageSizeBytes > 0;
    public bool IsStoreOnly => Update.IsStoreRedirectOnly;
    public string DownloadButtonText => IsStoreOnly ? "Abrir na Google Play" : "Baixar atualização";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadyToDownload))]
    private bool _isDownloading;

    [ObservableProperty]
    private double _downloadProgressPercentage;

    [ObservableProperty]
    private string _downloadStatusText = "Aguardando confirmação para iniciar o download.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadyToDownload))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _isDownloadedAndVerified;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _isInstallConfirmed;

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    private string? _verificationSummary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool IsReadyToDownload => !IsDownloading && !IsDownloadedAndVerified && !IsInstalling;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public Func<string, Task>? RequestOpenExternalUriAsync { get; set; }
    public Func<string, Task<bool>>? RequestOpenLocalInstallerAsync { get; set; }

    public event Action<bool>? CloseRequested;
    public event Action<string>? OpenExternalUriRequested;
    public event Action<string>? OpenLocalInstallerRequested;

    [RelayCommand]
    private async Task StartDownloadAsync()
    {
        if (!IsReadyToDownload)
        {
            return;
        }

        IsDownloading = true;
        ErrorMessage = null;
        DownloadProgressPercentage = 0;
        DownloadStatusText = IsStoreOnly
            ? "Preparando redirecionamento seguro..."
            : "Baixando pacote de atualização via HTTPS...";

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IUpdateService updateService = scope.ServiceProvider.GetRequiredService<IUpdateService>();

            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                DownloadProgressPercentage = p.ProgressPercentage;
                DownloadStatusText = p.TotalBytes is > 0
                    ? $"Baixando... {p.ProgressPercentage:F0}% ({p.BytesReceived / 1024.0 / 1024.0:F1} MB)"
                    : $"Baixando... ({p.BytesReceived / 1024.0:F0} KB)";
            });

            _stagedPackage = await updateService.DownloadAndVerifyPackageAsync(Update, progress, _downloadCts.Token);
            DownloadProgressPercentage = 100;
            VerificationSummary =
                $"Integridade SHA-256 validada ({_stagedPackage.ActualSha256[..Math.Min(16, _stagedPackage.ActualSha256.Length)]}…) • {_stagedPackage.SignatureSummary}";
            DownloadStatusText = "Pacote verificado e pronto para instalação.";
            IsDownloadedAndVerified = true;
            IsInstallConfirmed = IsStoreOnly;
        }
        catch (OperationCanceledException) when (_downloadCts is not null && _downloadCts.IsCancellationRequested)
        {
            DownloadStatusText = "Download cancelado.";
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Tempo limite excedido ao baixar a atualização. Verifique sua internet e tente novamente.";
            DownloadStatusText = "Tempo limite excedido.";
        }
        catch (DomainException ex)
        {
            ErrorMessage = ex.Message;
            DownloadStatusText = "Falha na validação da atualização.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Falha ao baixar/verificar atualização: {ex.Message}";
            DownloadStatusText = "Erro durante o download.";
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private bool CanInstall() => IsDownloadedAndVerified && IsInstallConfirmed && !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallUpdateAsync()
    {
        if (_stagedPackage is null || IsInstalling)
        {
            return;
        }

        IsInstalling = true;
        ErrorMessage = null;
        DownloadStatusText = "Criando backup preventivo dos dados locais...";

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IUpdateService updateService = scope.ServiceProvider.GetRequiredService<IUpdateService>();
            UpdateInstallLaunchResultDto result = await updateService.ApplyDownloadedUpdateAsync(_stagedPackage);

            DownloadStatusText = result.StatusMessage;

            if (!string.IsNullOrWhiteSpace(result.ExternalStoreUri))
            {
                if (RequestOpenExternalUriAsync is not null)
                {
                    await RequestOpenExternalUriAsync(result.ExternalStoreUri);
                }
                else
                {
                    OpenExternalUriRequested?.Invoke(result.ExternalStoreUri);
                }
            }
            else if (!result.RequiresAppExit && !string.IsNullOrWhiteSpace(result.StagedPackagePath))
            {
                if (RequestOpenLocalInstallerAsync is not null)
                {
                    bool launched = await RequestOpenLocalInstallerAsync(result.StagedPackagePath);
                    if (!launched)
                    {
                        ErrorMessage = "Não foi possível abrir o instalador do pacote neste dispositivo.";
                        DownloadStatusText = "Falha ao abrir instalador.";
                        return;
                    }
                }
                else
                {
                    OpenLocalInstallerRequested?.Invoke(result.StagedPackagePath);
                }
            }

            CloseRequested?.Invoke(result.RequiresAppExit);
        }
        catch (DomainException ex)
        {
            ErrorMessage = ex.Message;
            DownloadStatusText = "Ação necessária antes de instalar.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Falha ao aplicar atualização (dados preservados): {ex.Message}";
            DownloadStatusText = "Instalação interrompida com segurança.";
        }
        finally
        {
            IsInstalling = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _downloadCts?.Cancel();

        if (_stagedPackage is not null)
        {
            try
            {
                using IServiceScope scope = _scopeFactory.CreateScope();
                scope.ServiceProvider.GetService<IUpdateService>()?.DiscardStagedUpdate(_stagedPackage);
            }
            catch
            {
            }

            _stagedPackage = null;
        }

        CloseRequested?.Invoke(false);
    }
}
