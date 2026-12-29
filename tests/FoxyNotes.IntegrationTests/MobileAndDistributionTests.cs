using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Configuration;
using FoxyNotes.Infrastructure.Storage;
using FoxyNotes.Infrastructure.Updates;
using FoxyNotes.Sync;
using FoxyNotes.UI;
using FoxyNotes.UI.Services;
using FoxyNotes.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Svg.Skia;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class MobileAndDistributionTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private readonly RecordingShareService _shareRecorder = new();
    private ServiceProvider _serviceProvider = null!;

    public MobileAndDistributionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FoxyMobileDistTests_{Guid.NewGuid():N}");
    }

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot });
        services.AddCloudProviders();
        services.AddSync();
        services.AddSingleton<IShareContentService>(_shareRecorder);
        services.AddUI();
        services.AddSingleton<IThemeManager, TestThemeManager>();
        services.AddSingleton<IUiDispatcher, ImmediateDispatcher>();

        _serviceProvider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task MobileShellViewModel_Should_Support_BottomTabs_FabNote_EditorBack_And_Share()
    {
        MobileShellViewModel mobileVm = _serviceProvider.GetRequiredService<MobileShellViewModel>();
        await mobileVm.InitializeAsync();

        Assert.True(mobileVm.IsNotesTab);
        Assert.False(mobileVm.IsEditorScreenOpen);
        Assert.True(mobileVm.ShowFloatingActionButton);

        // 1. Tap '+' FAB creates a new note and navigates straight into full-screen editor
        await mobileVm.CreateNoteFromFabCommand.ExecuteAsync(null);
        Assert.True(mobileVm.IsEditorScreenOpen);
        Assert.False(mobileVm.ShowFloatingActionButton);
        Assert.True(mobileVm.Shell.HasSelectedNote);

        mobileVm.Shell.Editor.Title = "Nota Mobile Rápida";
        mobileVm.Shell.Editor.Blocks[0].RawMarkupText = "Conteúdo digitado no teclado virtual";

        // 2. Share note via platform IShareContentService
        await mobileVm.ShareActiveNoteCommand.ExecuteAsync(null);
        Assert.Equal("Nota Mobile Rápida", _shareRecorder.LastTitle);
        Assert.Contains("teclado virtual", _shareRecorder.LastBody, StringComparison.Ordinal);

        // 3. System Back closes editor cleanly while flushing pending auto-save
        bool handled = await mobileVm.TryHandleSystemBackAsync();
        Assert.True(handled);
        Assert.False(mobileVm.IsEditorScreenOpen);

        NoteListItemViewModel savedNote = Assert.Single(mobileVm.Shell.Notes, n => n.DisplayTitle == "Nota Mobile Rápida");
        Assert.Contains("teclado virtual", savedNote.PlainTextPreview, StringComparison.Ordinal);

        // 4. Switch tabs to Settings then Notebooks, then filter by Notebook -> opens Notes tab
        await mobileVm.SelectTabCommand.ExecuteAsync(MobileNavigationTab.Settings);
        Assert.True(mobileVm.IsSettingsTab);
        Assert.False(mobileVm.ShowFloatingActionButton);

        await mobileVm.SelectTabCommand.ExecuteAsync(MobileNavigationTab.Notebooks);
        Assert.True(mobileVm.IsNotebooksTab);
        Assert.NotEmpty(mobileVm.Shell.Notebooks);

        // 4b. Open User Guide tab and verify FAB is hidden and system Back returns to Notes
        await mobileVm.OpenGuideCommand.ExecuteAsync(null);
        Assert.True(mobileVm.IsGuideTab);
        Assert.True(mobileVm.ShowGuideStage);
        Assert.False(mobileVm.ShowFloatingActionButton);

        bool backFromGuide = await mobileVm.TryHandleSystemBackAsync();
        Assert.True(backFromGuide);
        Assert.True(mobileVm.IsNotesTab);

        await mobileVm.SelectTabCommand.ExecuteAsync(MobileNavigationTab.Notebooks);
        await mobileVm.OpenNotebookFilterCommand.ExecuteAsync(mobileVm.Shell.Notebooks[0]);
        Assert.True(mobileVm.IsNotesTab);
        Assert.False(mobileVm.IsEditorScreenOpen);

        // 5. Back on root Notes tab returns false (allows OS close)
        Assert.False(await mobileVm.TryHandleSystemBackAsync());
    }

    [Fact]
    public void InstalledAppVersion_Should_Be_1_0_3_4()
    {
        string? uiInfoVer = typeof(MobileShellViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()
            ?.InformationalVersion;

        Assert.Equal("1.0.3.4", uiInfoVer?.Split('+')[0]);

        IUpdateService updateService = _serviceProvider.GetRequiredService<IUpdateService>();
        Assert.NotNull(updateService);
    }

    [Fact]
    public async Task MobileShellViewModel_Should_Support_WhiteboardMode_And_UpdateSheetInstallFlow()
    {
        string customRoot = Path.Combine(Path.GetTempPath(), $"FoxyMobileUpd_{Guid.NewGuid():N}");
        var launcher = new RecordingFileLauncher();
        byte[] apkBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                System.IO.Compression.ZipArchiveEntry e = zip.CreateEntry("AndroidManifest.xml");
                using Stream s = e.Open();
                s.Write(System.Text.Encoding.UTF8.GetBytes("manifest"));
            }

            apkBytes = ms.ToArray();
        }

        string apkSha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(apkBytes));
        var stubUpdate = new StubMobileUpdateService(apkBytes, apkSha);

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = customRoot });
        services.AddCloudProviders();
        services.AddSync();
        services.AddSingleton<IShareContentService>(_shareRecorder);
        services.AddSingleton<IFileLauncher>(launcher);
        services.AddSingleton<IUpdateService>(stubUpdate);
        services.AddUI();
        services.AddSingleton<IThemeManager, TestThemeManager>();
        services.AddSingleton<IUiDispatcher, ImmediateDispatcher>();

        await using ServiceProvider sp = services.BuildServiceProvider();
        try
        {
            MobileShellViewModel mobileVm = sp.GetRequiredService<MobileShellViewModel>();
            await mobileVm.InitializeAsync();

            // 1. Mobile FAB chooser -> Nova lousa opens whiteboard note directly in editor
            mobileVm.OpenCreateNoteChooserCommand.Execute(null);
            Assert.True(mobileVm.IsCreateNoteChooserOpen);

            await mobileVm.CreateWhiteboardNoteFromFabCommand.ExecuteAsync(null);
            Assert.False(mobileVm.IsCreateNoteChooserOpen);
            Assert.True(mobileVm.IsEditorScreenOpen);
            Assert.True(mobileVm.Shell.Editor.IsDigitalNotebook);
            Assert.NotNull(mobileVm.Shell.Editor.DigitalNotebookSlot);
            Assert.Equal("pen", mobileVm.Shell.Editor.IconKey);
            Assert.True(await mobileVm.TryHandleSystemBackAsync());

            // 2. Check for update -> SettingsViewModel wires Mobile Update Bottom Sheet -> Download & Install
            await mobileVm.Shell.Settings.CheckForUpdatesCommand.ExecuteAsync(null);
            Assert.True(mobileVm.Shell.Settings.HasAvailableUpdate);
            Assert.NotNull(mobileVm.Shell.Settings.RequestOpenUpdateDialogAsync);

            Task openTask = mobileVm.Shell.Settings.OpenAvailableUpdateCommand.ExecuteAsync(null);
            Assert.True(mobileVm.IsUpdateSheetOpen);
            Assert.NotNull(mobileVm.MobileUpdateVm);

            await mobileVm.MobileUpdateVm!.StartDownloadCommand.ExecuteAsync(null);
            Assert.True(mobileVm.MobileUpdateVm.IsDownloadedAndVerified);

            mobileVm.MobileUpdateVm.IsInstallConfirmed = true;
            await mobileVm.MobileUpdateVm.InstallUpdateCommand.ExecuteAsync(null);
            await openTask;

            Assert.False(mobileVm.IsUpdateSheetOpen);
            Assert.NotNull(launcher.LastOpenedPath);
            Assert.EndsWith("FoxyNotes-1.0.3.1-android.apk", launcher.LastOpenedPath, StringComparison.Ordinal);
            Assert.True(File.Exists(launcher.LastOpenedPath));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(customRoot))
            {
                Directory.Delete(customRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Mobile_SwipeDelete_And_LongPress_Duplicate_Move_Should_Work_For_Notes_And_Notebooks()
    {
        MobileShellViewModel mobileVm = _serviceProvider.GetRequiredService<MobileShellViewModel>();
        await mobileVm.InitializeAsync();

        // Create two notebooks via Shell
        int nbIdx = 0;
        mobileVm.Shell.RequestNotebookDialogAsync = _ =>
        {
            nbIdx++;
            return Task.FromResult<CreateNotebookRequest?>(new CreateNotebookRequest(
                nbIdx == 1 ? "Mobile A" : "Mobile B",
                null,
                "folder",
                IconType.BootstrapIcon,
                "#6366F1"));
        };
        await mobileVm.Shell.CreateNewNotebookCommand.ExecuteAsync(null);
        await mobileVm.Shell.CreateNewNotebookCommand.ExecuteAsync(null);

        NotebookNavItemViewModel nbA = mobileVm.Shell.Notebooks.First(n => n.Name == "Mobile A");
        NotebookNavItemViewModel nbB = mobileVm.Shell.Notebooks.First(n => n.Name == "Mobile B");

        await mobileVm.OpenNotebookFilterCommand.ExecuteAsync(nbA);
        await mobileVm.CreateNoteFromFabCommand.ExecuteAsync(null);
        mobileVm.Shell.Editor.Title = "Nota Touch";
        mobileVm.Shell.Editor.Blocks[0].RawMarkupText = "Conteúdo mobile";
        Assert.True(await mobileVm.TryHandleSystemBackAsync());

        NoteListItemViewModel touchNote = Assert.Single(mobileVm.Shell.Notes);

        // Long-press on note -> opens action sheet -> Back closes it -> reopen and duplicate
        mobileVm.OpenNoteActionsCommand.Execute(touchNote);
        Assert.True(mobileVm.IsActionSheetOpen);
        Assert.True(await mobileVm.TryHandleSystemBackAsync());
        Assert.False(mobileVm.IsActionSheetOpen);

        mobileVm.OpenNoteActionsCommand.Execute(touchNote);
        await mobileVm.DuplicateContextTargetCommand.ExecuteAsync(null);
        Assert.Equal(2, mobileVm.Shell.Notes.Count);

        // Long-press duplicated note -> Move to Mobile B
        NoteListItemViewModel copyNote = mobileVm.Shell.Notes.First(n => n.DisplayTitle == "Nota Touch (Cópia)");
        mobileVm.OpenNoteActionsCommand.Execute(copyNote);
        await mobileVm.OpenMoveSheetFromContextCommand.ExecuteAsync(null);
        Assert.True(mobileVm.IsMoveSheetOpen);
        Assert.Contains(mobileVm.AvailableMoveTargets, t => t.Id == nbB.Id);
        await mobileVm.ConfirmMoveToTargetCommand.ExecuteAsync(nbB.Summary);
        Assert.Single(mobileVm.Shell.Notes);

        // Swipe-left delete on remaining note -> confirmation -> confirm deletes note
        NoteListItemViewModel remaining = Assert.Single(mobileVm.Shell.Notes);
        mobileVm.RequestDeleteNoteMobileCommand.Execute(remaining);
        Assert.True(mobileVm.IsDeleteNoteConfirmOpen);
        await mobileVm.ConfirmDeleteNoteMobileCommand.ExecuteAsync(null);
        Assert.Empty(mobileVm.Shell.Notes);

        // Long-press notebook Mobile A -> Duplicate -> creates "Mobile A (Cópia)"
        NotebookNavItemViewModel refreshedNbA = mobileVm.Shell.Notebooks.First(n => n.Id == nbA.Id);
        mobileVm.OpenNotebookActionsCommand.Execute(refreshedNbA);
        await mobileVm.DuplicateContextTargetCommand.ExecuteAsync(null);
        Assert.Contains(mobileVm.Shell.Notebooks, n => n.Name == "Mobile A (Cópia)");

        // Swipe-left delete on notebook Mobile B (contains moved note) -> choose Delete mode -> deletes cleanly
        NotebookNavItemViewModel refreshedNbB = mobileVm.Shell.Notebooks.First(n => n.Id == nbB.Id);
        await mobileVm.RequestDeleteNotebookMobileCommand.ExecuteAsync(refreshedNbB);
        Assert.True(mobileVm.IsDeleteNotebookSheetOpen);
        Assert.NotNull(mobileVm.MobileDeleteNotebookVm);
        mobileVm.MobileDeleteNotebookVm!.ChooseDeleteNotesModeCommand.Execute(null);
        mobileVm.MobileDeleteNotebookVm.ExplicitDeleteNotesConfirmed = true;
        mobileVm.MobileDeleteNotebookVm.ConfirmCommand.Execute(null);
        await Task.Delay(120);
        Assert.DoesNotContain(mobileVm.Shell.Notebooks, n => n.Id == nbB.Id);
    }

    [Fact]
    public async Task DistributionManifest_And_DiGraph_Should_BuildCompletePlayAndDesktopManifest()
    {
        string distDir = Path.Combine(_tempRoot, "release-out");
        Directory.CreateDirectory(distDir);

        await File.WriteAllBytesAsync(Path.Combine(distDir, "FoxyNotes-Setup-1.0.0-x64.exe"), [0x4D, 0x5A, 0x90, 0x00]);
        await File.WriteAllBytesAsync(Path.Combine(distDir, "FoxyNotes-1.0.0-x86_64.AppImage"), [0x7F, 0x45, 0x4C, 0x46]);
        await File.WriteAllBytesAsync(Path.Combine(distDir, "FoxyNotes-1.0.0.apk"), [0x50, 0x4B, 0x03, 0x04]);

        UpdateManifestDocument manifest = await UpdateManifestBuilder.BuildFromDirectoryAsync(
            distDir,
            version: "1.0.0",
            baseDownloadUrl: "https://updates.foxynotes.app/packages",
            releaseNotes: "Lançamento 1.0.0",
            publishedAt: DateTimeOffset.UtcNow,
            playStoreUrl: "https://play.google.com/store/apps/details?id=com.foxynotes.app");

        Assert.Equal("1.0.0", manifest.LatestVersion);
        Assert.Contains(manifest.Packages, p => p.Platform == UpdatePlatformKind.Windows && p.PackageFormat == UpdatePackageFormat.WindowsInstallerExe);
        Assert.Contains(manifest.Packages, p => p.Platform == UpdatePlatformKind.Linux && p.PackageFormat == UpdatePackageFormat.LinuxAppImage);
        Assert.Contains(manifest.Packages, p => p.Platform == UpdatePlatformKind.Android && p.PackageFormat == UpdatePackageFormat.AndroidApk);
        Assert.Contains(manifest.Packages, p => p.Platform == UpdatePlatformKind.Android && p.PackageFormat == UpdatePackageFormat.GooglePlayStore);

        await _serviceProvider.GetRequiredService<IAppInitializer>().InitializeAsync();
        using IServiceScope scope = _serviceProvider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IUpdateService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ISyncService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<MainShellViewModel>());
    }

    [Fact]
    public void KitsuneLogoSvg_Should_BeEmbedded_And_RenderValidVectorDimensions()
    {
        string uiLogoPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "FoxyNotes.UI", "Assets", "foxynotes-logo.svg"));
        string packLogoPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "packaging", "assets", "foxynotes.svg"));

        Assert.True(File.Exists(uiLogoPath));
        Assert.True(File.Exists(packLogoPath));

        using var svg = new SKSvg();
        SKPicture? picture = svg.Load(uiLogoPath);
        Assert.NotNull(picture);
        Assert.True(picture!.CullRect.Width > 0);
        Assert.True(picture.CullRect.Height > 0);

        string icoPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "FoxyNotes.UI", "Assets", "foxynotes-icon.ico"));
        Assert.True(File.Exists(icoPath));
        byte[] icoHeader = File.ReadAllBytes(icoPath).Take(4).ToArray();
        Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x00 }, icoHeader);
    }

    [Fact]
    public async Task DeploymentConfigLoader_Should_Load_OAuth_And_UpdateUrl_FromJson()
    {
        string cfgDir = Path.Combine(_tempRoot, "cfg");
        Directory.CreateDirectory(cfgDir);

        string json = """
        {
          "updateManifestUrl": "https://github.com/test/FoxyNotes/releases/latest/download/manifest.json",
          "oauth": {
            "googleClientId": "test-google-id",
            "googleClientSecret": "test-google-secret"
          }
        }
        """;
        await File.WriteAllTextAsync(Path.Combine(cfgDir, "foxynotes.config.json"), json);

        (AppUpdateOptions updateOpts, CloudOAuthOptions oauthOpts) = FoxyNotesDeploymentConfigLoader.Load(cfgDir);

        Assert.Equal("https://github.com/test/FoxyNotes/releases/latest/download/manifest.json", updateOpts.DefaultManifestUrl);
        Assert.Equal("test-google-id", oauthOpts.GoogleClientId);
        Assert.Equal("test-google-secret", oauthOpts.GoogleClientSecret);

        (AppUpdateOptions fallbackOpts, _) = FoxyNotesDeploymentConfigLoader.Load(Path.Combine(_tempRoot, "missing-dir"));
        Assert.Equal(FoxyNotesDeploymentConfigLoader.OfficialGitHubUpdateManifestUrl, fallbackOpts.DefaultManifestUrl);
    }

    [Fact]
    public async Task DeploymentConfigLoader_Should_Parse_GoogleCloud_ClientSecretJson_And_SettingsVm_Should_Hide_Manual_Form()
    {
        string cfgDir = Path.Combine(_tempRoot, "google-secret-cfg");
        Directory.CreateDirectory(cfgDir);

        string googleConsoleJson = """
        {
          "installed": {
            "client_id": "999999-abc.apps.googleusercontent.com",
            "project_id": "foxynotes-app",
            "auth_uri": "https://accounts.google.com/o/oauth2/auth",
            "token_uri": "https://oauth2.googleapis.com/token",
            "client_secret": "GOCSPX-test-secret-value"
          }
        }
        """;
        await File.WriteAllTextAsync(Path.Combine(cfgDir, "client_secret_desktop.json"), googleConsoleJson);

        (_, CloudOAuthOptions loadedFromGoogleFile) = FoxyNotesDeploymentConfigLoader.Load(cfgDir);
        Assert.Equal("999999-abc.apps.googleusercontent.com", loadedFromGoogleFile.GoogleClientId);
        Assert.Equal("GOCSPX-test-secret-value", loadedFromGoogleFile.GoogleClientSecret);

        await _serviceProvider.GetRequiredService<IAppInitializer>().InitializeAsync();
        using IServiceScope scope = _serviceProvider.CreateScope();
        ICloudAccountService cloudSvc = scope.ServiceProvider.GetRequiredService<ICloudAccountService>();
        await cloudSvc.SaveOAuthConfigurationAsync(loadedFromGoogleFile);

        var settingsVm = new SettingsViewModel(
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new TestThemeManager());
        await settingsVm.LoadAsync();

        Assert.True(settingsVm.HasConfiguredGoogleOAuth);
        Assert.False(settingsVm.NeedsManualOAuthSetup);
        Assert.False(settingsVm.IsOAuthConfigExpanded);
    }

    private sealed class RecordingShareService : IShareContentService
    {
        public string? LastTitle { get; private set; }
        public string? LastBody { get; private set; }

        public Task<bool> ShareNoteAsync(string title, string plainText, CancellationToken ct = default)
        {
            LastTitle = title;
            LastBody = plainText;
            return Task.FromResult(true);
        }
    }

    private sealed class TestThemeManager : IThemeManager
    {
        public void ApplyTheme(AppThemeMode mode)
        {
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public Task InvokeAsync(Func<Task> action) => action();
    }

    private sealed class RecordingFileLauncher : IFileLauncher
    {
        public string? LastOpenedPath { get; private set; }

        public Task<bool> OpenLocalFileAsync(string localFilePath, CancellationToken ct = default)
        {
            LastOpenedPath = localFilePath;
            return Task.FromResult(true);
        }
    }

    private sealed class StubMobileUpdateService(byte[] apkBytes, string sha256) : IUpdateService
    {
        public string GetInstalledVersion() => "1.0.3";
        public Task<string?> GetManifestUrlAsync(CancellationToken ct = default) => Task.FromResult<string?>("https://updates.foxynotes.example/manifest.json");
        public Task SetManifestUrlAsync(string? manifestUrl, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetAutoCheckEnabledAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task SetAutoCheckEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public void DiscardStagedUpdate(DownloadedUpdatePackageDto? downloadedPackage) { }

        public Task<UpdateCheckResultDto> CheckForUpdatesAsync(CancellationToken ct = default)
        {
            var asset = new UpdatePackageAsset(
                UpdatePlatformKind.Android,
                "any",
                UpdatePackageFormat.AndroidApk,
                "https://updates.foxynotes.example/FoxyNotes-1.0.3.1-android.apk",
                "FoxyNotes-1.0.3.1-android.apk",
                apkBytes.LongLength,
                sha256);

            var info = new AvailableUpdateInfoDto(
                "1.0.3",
                "1.0.3.1",
                DateTimeOffset.UtcNow,
                "Novo modo Lousa e correção de atualização Android",
                asset,
                UpdatePlatformKind.Android,
                "arm64");

            return Task.FromResult(new UpdateCheckResultDto(true, true, "1.0.3", info, "Nova versão 1.0.3.1 disponível!"));
        }

        public async Task<DownloadedUpdatePackageDto> DownloadAndVerifyPackageAsync(
            AvailableUpdateInfoDto update,
            IProgress<UpdateDownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            string dir = Path.Combine(Path.GetTempPath(), $"FoxyStubApk_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            string filePath = Path.Combine(dir, update.Asset.FileName);
            await File.WriteAllBytesAsync(filePath, apkBytes, ct);
            progress?.Report(new UpdateDownloadProgress(apkBytes.LongLength, apkBytes.LongLength, 100));
            return new DownloadedUpdatePackageDto(update.LatestVersion, update.Asset, filePath, sha256, SignatureVerificationStatus.NotApplicable, "SHA-256 verificado");
        }

        public Task<UpdateInstallLaunchResultDto> ApplyDownloadedUpdateAsync(DownloadedUpdatePackageDto downloadedPackage, CancellationToken ct = default) =>
            Task.FromResult(new UpdateInstallLaunchResultDto(true, false, null, downloadedPackage.LocalFilePath, Path.GetTempPath(), "APK pronto"));
    }
}
