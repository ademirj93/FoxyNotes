using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders;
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

        await mobileVm.OpenNotebookFilterCommand.ExecuteAsync(mobileVm.Shell.Notebooks[0]);
        Assert.True(mobileVm.IsNotesTab);
        Assert.False(mobileVm.IsEditorScreenOpen);

        // 5. Back on root Notes tab returns false (allows OS close)
        Assert.False(await mobileVm.TryHandleSystemBackAsync());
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
}
