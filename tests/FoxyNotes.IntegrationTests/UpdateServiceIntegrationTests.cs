using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Storage;
using FoxyNotes.Infrastructure.Updates;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class UpdateServiceIntegrationTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private readonly string _releaseArtifactsDir;
    private readonly StubHttpHandler _httpHandler = new();

    public UpdateServiceIntegrationTests()
    {
        string id = Guid.NewGuid().ToString("N");
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FoxyUpdateRoot_{id}");
        _releaseArtifactsDir = Path.Combine(Path.GetTempPath(), $"FoxyReleaseDist_{id}");
        Directory.CreateDirectory(_releaseArtifactsDir);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        if (Directory.Exists(_releaseArtifactsDir))
        {
            Directory.Delete(_releaseArtifactsDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task ManifestBuilder_CheckDownloadAndVerify_Should_ValidateSha256_And_ReportProgress()
    {
        byte[] fakeExeBytes = BuildMinimalValidPeBytes(4096);
        byte[] fakeAppImageBytes = BuildValidMagicBinary([0x7F, 0x45, 0x4C, 0x46], 4096);
        byte[] fakeApkBytes = BuildMinimalValidApkBytes();

        await File.WriteAllBytesAsync(Path.Combine(_releaseArtifactsDir, "FoxyNotes-Setup-0.8.0-x64.exe"), fakeExeBytes);
        await File.WriteAllBytesAsync(Path.Combine(_releaseArtifactsDir, "FoxyNotes-0.8.0-x64.AppImage"), fakeAppImageBytes);
        await File.WriteAllBytesAsync(Path.Combine(_releaseArtifactsDir, "FoxyNotes-0.8.0.apk"), fakeApkBytes);

        UpdateManifestDocument manifest = await UpdateManifestBuilder.BuildFromDirectoryAsync(
            _releaseArtifactsDir,
            version: "0.8.0",
            baseDownloadUrl: "https://updates.foxynotes.example/packages",
            releaseNotes: "- Sincronização rápida\n- Correções gerais",
            publishedAt: DateTimeOffset.UtcNow);

        Assert.Equal(3, manifest.Packages.Count);
        string manifestJson = UpdateManifestBuilder.SerializeManifest(manifest);

        // Include UTF-8 BOM (0xEF 0xBB 0xBF) to ensure client tolerates BOM-prefixed manifests
        byte[] manifestWithBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(manifestJson)];
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", manifestWithBom, "application/json");
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/packages/FoxyNotes-Setup-0.8.0-x64.exe", fakeExeBytes);
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/packages/FoxyNotes-0.8.0-x64.AppImage", fakeAppImageBytes);
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/packages/FoxyNotes-0.8.0.apk", fakeApkBytes);

        await using ServiceProvider sp = await BuildHostAsync(
            new AppUpdateOptions
            {
                InstalledVersionOverride = "0.7.0",
                DisableExternalProcessLaunchForTesting = true,
                SimulatedPlatformOverride = UpdatePlatformKind.Windows,
                SimulatedArchitectureOverride = "x64"
            });

        await using AsyncServiceScope scope = sp.CreateAsyncScope();
        IUpdateService updateService = scope.ServiceProvider.GetRequiredService<IUpdateService>();
        await updateService.SetManifestUrlAsync("https://updates.foxynotes.example/manifest.json");

        UpdateCheckResultDto check = await updateService.CheckForUpdatesAsync();
        Assert.True(check.IsServerConfigured);
        Assert.True(check.IsUpdateAvailable);
        Assert.NotNull(check.AvailableUpdate);
        Assert.Equal("0.8.0", check.AvailableUpdate!.LatestVersion);
        Assert.Equal(UpdatePackageFormat.WindowsInstallerExe, check.AvailableUpdate.Asset.PackageFormat);

        double lastReportedPct = 0;
        var progress = new SyncProgress<UpdateDownloadProgress>(p => lastReportedPct = p.ProgressPercentage);

        DownloadedUpdatePackageDto downloaded = await updateService.DownloadAndVerifyPackageAsync(
            check.AvailableUpdate, progress);

        Assert.True(File.Exists(downloaded.LocalFilePath));
        Assert.Equal(100, lastReportedPct);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(fakeExeBytes)), downloaded.ActualSha256);
    }

    [Fact]
    public async Task SecurityGuards_Should_RejectHttp_RedirectDowngrade_Downgrades_And_TamperedSha256()
    {
        byte[] exeBytes = BuildMinimalValidPeBytes(1024);
        string realSha = Convert.ToHexStringLower(SHA256.HashData(exeBytes));

        await using ServiceProvider sp = await BuildHostAsync(
            new AppUpdateOptions
            {
                InstalledVersionOverride = "0.8.0",
                DisableExternalProcessLaunchForTesting = true,
                SimulatedPlatformOverride = UpdatePlatformKind.Windows,
                SimulatedArchitectureOverride = "x64"
            });

        await using AsyncServiceScope scope = sp.CreateAsyncScope();
        IUpdateService updateService = scope.ServiceProvider.GetRequiredService<IUpdateService>();

        // 1. Reject insecure HTTP scheme
        await Assert.ThrowsAsync<DomainException>(() =>
            updateService.SetManifestUrlAsync("http://updates.foxynotes.example/manifest.json"));

        // 2. Reject HTTPS -> HTTP redirect downgrade
        _httpHandler.RegisterRedirect("https://updates.foxynotes.example/redirect.json", "http://insecure.example/manifest.json");
        await updateService.SetManifestUrlAsync("https://updates.foxynotes.example/redirect.json");
        await Assert.ThrowsAsync<DomainException>(() => updateService.CheckForUpdatesAsync());

        // 3. Reject downgrade when server announces older version 0.7.0 vs installed 0.8.0
        var olderManifest = new UpdateManifestDocument(
            1, "stable", "0.7.0", null, DateTimeOffset.UtcNow, "Old",
            [new UpdatePackageAsset(UpdatePlatformKind.Windows, "x64", UpdatePackageFormat.WindowsInstallerExe, "https://updates.foxynotes.example/old.exe", "old.exe", exeBytes.Length, realSha)]);

        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", Encoding.UTF8.GetBytes(UpdateManifestBuilder.SerializeManifest(olderManifest)));
        await updateService.SetManifestUrlAsync("https://updates.foxynotes.example/manifest.json");

        UpdateCheckResultDto downgradeCheck = await updateService.CheckForUpdatesAsync();
        Assert.False(downgradeCheck.IsUpdateAvailable);

        // 4. Reject tampered binary bytes with wrong SHA-256 and remove staged files
        var validManifest = new UpdateManifestDocument(
            1, "stable", "0.9.0", null, DateTimeOffset.UtcNow, "New",
            [new UpdatePackageAsset(UpdatePlatformKind.Windows, "x64", UpdatePackageFormat.WindowsInstallerExe, "https://updates.foxynotes.example/tampered.exe", "FoxyNotes-0.9.0.exe", exeBytes.Length, realSha)]);

        byte[] tamperedBytes = [.. exeBytes];
        tamperedBytes[^1] ^= 0xFF;

        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", Encoding.UTF8.GetBytes(UpdateManifestBuilder.SerializeManifest(validManifest)));
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/tampered.exe", tamperedBytes);

        UpdateCheckResultDto updateAvailable = await updateService.CheckForUpdatesAsync();
        Assert.True(updateAvailable.IsUpdateAvailable);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            updateService.DownloadAndVerifyPackageAsync(updateAvailable.AvailableUpdate!));

        string stagingDir = Path.Combine(_tempRoot, "updates", "staging", "0.9.0");
        Assert.Empty(Directory.Exists(stagingDir) ? Directory.GetFiles(stagingDir) : []);

        // 5. Reject unsigned .exe when manifest explicitly requires a digital signature
        var sigRequiredManifest = new UpdateManifestDocument(
            1, "stable", "0.9.1", null, DateTimeOffset.UtcNow, "Signed only",
            [new UpdatePackageAsset(UpdatePlatformKind.Windows, "x64", UpdatePackageFormat.WindowsInstallerExe, "https://updates.foxynotes.example/unsigned.exe", "FoxyNotes-0.9.1.exe", exeBytes.Length, realSha, SignatureRequired: true)]);

        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", Encoding.UTF8.GetBytes(UpdateManifestBuilder.SerializeManifest(sigRequiredManifest)));
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/unsigned.exe", exeBytes);

        UpdateCheckResultDto sigCheck = await updateService.CheckForUpdatesAsync();
        await Assert.ThrowsAsync<DomainException>(() =>
            updateService.DownloadAndVerifyPackageAsync(sigCheck.AvailableUpdate!));
    }

    [Fact]
    public async Task ApplyDownloadedUpdate_Should_CreateBackup_PreserveUserData_And_SupportLinuxAndAndroid()
    {
        byte[] apkBytes = BuildMinimalValidApkBytes();
        string apkSha = Convert.ToHexStringLower(SHA256.HashData(apkBytes));

        var androidManifest = new UpdateManifestDocument(
            1, "stable", "0.8.0", null, DateTimeOffset.UtcNow, "Mobile release",
            [
                new UpdatePackageAsset(
                    UpdatePlatformKind.Android,
                    "any",
                    UpdatePackageFormat.AndroidApk,
                    "https://updates.foxynotes.example/FoxyNotes-0.8.0.apk",
                    "FoxyNotes-0.8.0.apk",
                    apkBytes.Length,
                    apkSha)
            ]);

        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", Encoding.UTF8.GetBytes(UpdateManifestBuilder.SerializeManifest(androidManifest)));
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/FoxyNotes-0.8.0.apk", apkBytes);

        await using ServiceProvider sp = await BuildHostAsync(
            new AppUpdateOptions
            {
                InstalledVersionOverride = "0.7.0",
                DisableExternalProcessLaunchForTesting = true,
                SimulatedPlatformOverride = UpdatePlatformKind.Android,
                SimulatedArchitectureOverride = "arm64"
            });

        Guid createdNoteId;
        await using (AsyncServiceScope noteScope = sp.CreateAsyncScope())
        {
            NoteDetailDto note = await noteScope.ServiceProvider.GetRequiredService<INoteService>()
                .CreateNoteAsync(null, "Nota que não pode ser apagada", NoteDocument.FromPlainText("Dados intactos"));
            createdNoteId = note.Id;
        }

        await using AsyncServiceScope updateScope = sp.CreateAsyncScope();
        IUpdateService updateService = updateScope.ServiceProvider.GetRequiredService<IUpdateService>();
        await updateService.SetManifestUrlAsync("https://updates.foxynotes.example/manifest.json");

        UpdateCheckResultDto check = await updateService.CheckForUpdatesAsync();
        Assert.True(check.IsUpdateAvailable);

        DownloadedUpdatePackageDto downloaded = await updateService.DownloadAndVerifyPackageAsync(check.AvailableUpdate!);
        UpdateInstallLaunchResultDto apply = await updateService.ApplyDownloadedUpdateAsync(downloaded);

        Assert.True(apply.LaunchedSuccessfully);
        Assert.False(apply.RequiresAppExit);
        Assert.True(Directory.Exists(apply.SafetyBackupDirectory));
        Assert.True(File.Exists(Path.Combine(apply.SafetyBackupDirectory, "foxynotes.db")));

        // User note remains intact after update preparation
        NoteDetailDto? preserved = await updateScope.ServiceProvider.GetRequiredService<INoteService>()
            .GetNoteByIdAsync(createdNoteId);
        Assert.NotNull(preserved);
        Assert.Equal("Nota que não pode ser apagada", preserved!.Title);

        // Verify Linux AppImage swap & rollback script contains atomic rollback logic
        string linuxScript = PlatformUpdateInstaller.BuildLinuxAppImageSwapScript();
        Assert.Contains("rollback()", linuxScript, StringComparison.Ordinal);
        Assert.Contains("BACKUP_FILE=\"${TARGET_FILE}.bak\"", linuxScript, StringComparison.Ordinal);
        Assert.Contains("chmod +x \"$TARGET_FILE\"", linuxScript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CorruptedFormatMagicHeader_Should_BeRejected_EvenWhenShaMatches()
    {
        byte[] fakeHtmlSpoof = Encoding.UTF8.GetBytes("<html>502 Bad Gateway</html>");
        string spoofSha = Convert.ToHexStringLower(SHA256.HashData(fakeHtmlSpoof));

        var manifest = new UpdateManifestDocument(
            1, "stable", "0.8.0", null, DateTimeOffset.UtcNow, "Broken CDN page",
            [
                new UpdatePackageAsset(
                    UpdatePlatformKind.Windows,
                    "x64",
                    UpdatePackageFormat.WindowsInstallerExe,
                    "https://updates.foxynotes.example/spoof.exe",
                    "FoxyNotes-0.8.0.exe",
                    fakeHtmlSpoof.Length,
                    spoofSha)
            ]);

        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", Encoding.UTF8.GetBytes(UpdateManifestBuilder.SerializeManifest(manifest)));
        _httpHandler.RegisterBytes("https://updates.foxynotes.example/spoof.exe", fakeHtmlSpoof);

        await using ServiceProvider sp = await BuildHostAsync(
            new AppUpdateOptions
            {
                InstalledVersionOverride = "0.7.0",
                DisableExternalProcessLaunchForTesting = true,
                SimulatedPlatformOverride = UpdatePlatformKind.Windows,
                SimulatedArchitectureOverride = "x64"
            });

        await using AsyncServiceScope scope = sp.CreateAsyncScope();
        IUpdateService updateService = scope.ServiceProvider.GetRequiredService<IUpdateService>();
        await updateService.SetManifestUrlAsync("https://updates.foxynotes.example/manifest.json");

        UpdateCheckResultDto check = await updateService.CheckForUpdatesAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            updateService.DownloadAndVerifyPackageAsync(check.AvailableUpdate!));
    }

    [Fact]
    public async Task GitHubSingleReleaseMultiDevice_Should_FallbackOn404Manifest_And_ResolveByPlatformAndArch()
    {
        byte[] winX64Bytes = BuildMinimalValidPeBytes(4096);
        byte[] winArm64Bytes = BuildMinimalValidPeBytes(4096);
        byte[] apkBytes = BuildMinimalValidApkBytes();
        string winX64Sha = Convert.ToHexStringLower(SHA256.HashData(winX64Bytes));
        string winArm64Sha = Convert.ToHexStringLower(SHA256.HashData(winArm64Bytes));
        string apkSha = Convert.ToHexStringLower(SHA256.HashData(apkBytes));

        // Simulate a single GitHub Release ("V1.0.2") containing all device compilations WITHOUT manifest.json
        string githubReleaseJson = $$"""
        {
          "tag_name": "V1.0.2",
          "name": "V1.0.2",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-23T19:51:46Z",
          "body": "Release multiplataforma 1.0.2",
          "assets": [
            {
              "name": "FoxyNotes-Setup-1.0.2-win-x64.exe",
              "size": {{winX64Bytes.Length}},
              "browser_download_url": "https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-x64.exe",
              "digest": "sha256:{{winX64Sha}}"
            },
            {
              "name": "FoxyNotes-Setup-1.0.2-win-arm64.exe",
              "size": {{winArm64Bytes.Length}},
              "browser_download_url": "https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-arm64.exe",
              "digest": null
            },
            {
              "name": "FoxyNotes-Setup-1.0.2-win-arm64.exe.sha256",
              "size": 101,
              "browser_download_url": "https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-arm64.exe.sha256"
            },
            {
              "name": "FoxyNotes-1.0.2-android.apk",
              "size": {{apkBytes.Length}},
              "browser_download_url": "https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-1.0.2-android.apk",
              "digest": "sha256:{{apkSha}}"
            }
          ]
        }
        """;

        // manifest.json intentionally NOT registered -> returns 404!
        _httpHandler.RegisterBytes("https://api.github.com/repos/ademirj93/FoxyNotes/releases/latest", Encoding.UTF8.GetBytes(githubReleaseJson), "application/json");
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-arm64.exe.sha256", Encoding.UTF8.GetBytes($"{winArm64Sha} *FoxyNotes-Setup-1.0.2-win-arm64.exe"));
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-x64.exe", winX64Bytes);
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-arm64.exe", winArm64Bytes);
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-1.0.2-android.apk", apkBytes);

        // 1. Windows x64 picks win-x64 .exe via GitHub digest
        await using (ServiceProvider spX64 = await BuildHostAsync(new AppUpdateOptions
        {
            InstalledVersionOverride = "1.0.0",
            DisableExternalProcessLaunchForTesting = true,
            SimulatedPlatformOverride = UpdatePlatformKind.Windows,
            SimulatedArchitectureOverride = "x64"
        }))
        {
            await using AsyncServiceScope scope = spX64.CreateAsyncScope();
            IUpdateService svc = scope.ServiceProvider.GetRequiredService<IUpdateService>();
            await svc.SetManifestUrlAsync("https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json");

            UpdateCheckResultDto check = await svc.CheckForUpdatesAsync();
            Assert.True(check.IsUpdateAvailable);
            Assert.Equal("1.0.2", check.AvailableUpdate!.LatestVersion);
            Assert.Equal("FoxyNotes-Setup-1.0.2-win-x64.exe", check.AvailableUpdate.Asset.FileName);
            Assert.Equal(winX64Sha, check.AvailableUpdate.Asset.Sha256);

            DownloadedUpdatePackageDto dl = await svc.DownloadAndVerifyPackageAsync(check.AvailableUpdate);
            Assert.True(File.Exists(dl.LocalFilePath));
        }

        // 2. Windows ARM64 picks win-arm64 .exe resolving SHA-256 from sidecar .sha256 file even if a partial x64-only manifest.json exists
        var partialManifest = new UpdateManifestDocument(
            1, "stable", "1.0.2", null, DateTimeOffset.UtcNow, "Partial",
            [new UpdatePackageAsset(UpdatePlatformKind.Windows, "x64", UpdatePackageFormat.WindowsInstallerExe, "https://github.com/ademirj93/FoxyNotes/releases/download/V1.0.2/FoxyNotes-Setup-1.0.2-win-x64.exe", "FoxyNotes-Setup-1.0.2-win-x64.exe", winX64Bytes.Length, winX64Sha)]);
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json", Encoding.UTF8.GetBytes(UpdateManifestBuilder.SerializeManifest(partialManifest)), "application/json");

        await using (ServiceProvider spArm64 = await BuildHostAsync(new AppUpdateOptions
        {
            InstalledVersionOverride = "1.0.0",
            DisableExternalProcessLaunchForTesting = true,
            SimulatedPlatformOverride = UpdatePlatformKind.Windows,
            SimulatedArchitectureOverride = "arm64"
        }))
        {
            await using AsyncServiceScope scope = spArm64.CreateAsyncScope();
            IUpdateService svc = scope.ServiceProvider.GetRequiredService<IUpdateService>();
            await svc.SetManifestUrlAsync("https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json");

            UpdateCheckResultDto check = await svc.CheckForUpdatesAsync();
            Assert.True(check.IsUpdateAvailable);
            Assert.Equal("FoxyNotes-Setup-1.0.2-win-arm64.exe", check.AvailableUpdate!.Asset.FileName);
            Assert.Equal(winArm64Sha, check.AvailableUpdate.Asset.Sha256);
        }

        // 3. Android picks .apk cleanly from same release
        await using (ServiceProvider spAndroid = await BuildHostAsync(new AppUpdateOptions
        {
            InstalledVersionOverride = "1.0.0",
            DisableExternalProcessLaunchForTesting = true,
            SimulatedPlatformOverride = UpdatePlatformKind.Android,
            SimulatedArchitectureOverride = "arm64"
        }))
        {
            await using AsyncServiceScope scope = spAndroid.CreateAsyncScope();
            IUpdateService svc = scope.ServiceProvider.GetRequiredService<IUpdateService>();
            await svc.SetManifestUrlAsync("https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json");

            UpdateCheckResultDto check = await svc.CheckForUpdatesAsync();
            Assert.True(check.IsUpdateAvailable);
            Assert.Equal("FoxyNotes-1.0.2-android.apk", check.AvailableUpdate!.Asset.FileName);
            Assert.Equal(apkSha, check.AvailableUpdate.Asset.Sha256);
        }
    }

    private async Task<ServiceProvider> BuildHostAsync(AppUpdateOptions updateOptions)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot }, updateOptions);
        services.AddSingleton(new HttpClient(_httpHandler, disposeHandler: false));

        ServiceProvider sp = services.BuildServiceProvider();
        await sp.GetRequiredService<IAppInitializer>().InitializeAsync();
        return sp;
    }

    private static byte[] BuildMinimalValidPeBytes(int totalLength)
    {
        byte[] pe = new byte[Math.Max(totalLength, 512)];
        // DOS header ("MZ") + e_lfanew = 0x80
        pe[0] = 0x4D;
        pe[1] = 0x5A;
        BitConverter.TryWriteBytes(pe.AsSpan(0x3C, 4), 0x80);

        // PE signature ("PE\0\0")
        pe[0x80] = 0x50;
        pe[0x81] = 0x45;

        // IMAGE_FILE_HEADER (AMD64 = 0x8664, OptionalHeader = 240 bytes, Executable)
        BitConverter.TryWriteBytes(pe.AsSpan(0x84, 2), (ushort)0x8664);
        BitConverter.TryWriteBytes(pe.AsSpan(0x94, 2), (ushort)240);
        BitConverter.TryWriteBytes(pe.AsSpan(0x96, 2), (ushort)0x0022);

        // IMAGE_OPTIONAL_HEADER64 (PE32+ = 0x020B, alignments, SizeOfImage, SizeOfHeaders, Windows GUI)
        BitConverter.TryWriteBytes(pe.AsSpan(0x98, 2), (ushort)0x020B);
        BitConverter.TryWriteBytes(pe.AsSpan(0x98 + 0x20, 4), 0x1000);
        BitConverter.TryWriteBytes(pe.AsSpan(0x98 + 0x24, 4), 0x0200);
        BitConverter.TryWriteBytes(pe.AsSpan(0x98 + 0x38, 4), 0x1000);
        BitConverter.TryWriteBytes(pe.AsSpan(0x98 + 0x3C, 4), 0x0200);
        BitConverter.TryWriteBytes(pe.AsSpan(0x98 + 0x44, 2), (ushort)2);
        BitConverter.TryWriteBytes(pe.AsSpan(0x98 + 0x6C, 4), 16);

        return pe;
    }

    private static byte[] BuildValidMagicBinary(byte[] magicHeader, int totalLength)
    {
        byte[] buffer = new byte[totalLength];
        Array.Copy(magicHeader, buffer, magicHeader.Length);
        return buffer;
    }

    private static byte[] BuildMinimalValidApkBytes()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.CreateEntry("AndroidManifest.xml");
            using Stream s = entry.Open();
            s.Write(Encoding.UTF8.GetBytes("binary-manifest-placeholder"));
        }

        return ms.ToArray();
    }

    private sealed class SyncProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    [Fact]
    public async Task Android_FourPart_Update_1_0_3_To_1_0_3_1_Should_Detect_Download_And_Prepare_Apk()
    {
        byte[] apkBytes = BuildMinimalValidApkBytes();
        await File.WriteAllBytesAsync(Path.Combine(_releaseArtifactsDir, "FoxyNotes-1.0.3.1-android.apk"), apkBytes);

        UpdateManifestDocument manifest = await UpdateManifestBuilder.BuildFromDirectoryAsync(
            _releaseArtifactsDir,
            version: "1.0.3.1",
            baseDownloadUrl: "https://github.com/ademirj93/FoxyNotes/releases/latest/download",
            releaseNotes: "Correção download Android e modo lousa",
            publishedAt: DateTimeOffset.UtcNow);

        string json = UpdateManifestBuilder.SerializeManifest(manifest);
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json", Encoding.UTF8.GetBytes(json), "application/json");
        _httpHandler.RegisterBytes("https://github.com/ademirj93/FoxyNotes/releases/latest/download/FoxyNotes-1.0.3.1-android.apk", apkBytes);

        await using ServiceProvider sp = await BuildHostAsync(
            new AppUpdateOptions
            {
                InstalledVersionOverride = "1.0.3",
                DisableExternalProcessLaunchForTesting = true,
                SimulatedPlatformOverride = UpdatePlatformKind.Android,
                SimulatedArchitectureOverride = "arm64"
            });

        await using AsyncServiceScope scope = sp.CreateAsyncScope();
        IUpdateService updater = scope.ServiceProvider.GetRequiredService<IUpdateService>();
        await updater.SetManifestUrlAsync("https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json");

        UpdateCheckResultDto check = await updater.CheckForUpdatesAsync();
        Assert.True(check.IsUpdateAvailable);
        Assert.Equal("1.0.3.1", check.AvailableUpdate!.LatestVersion);
        Assert.Equal(UpdatePackageFormat.AndroidApk, check.AvailableUpdate.Asset.PackageFormat);

        DownloadedUpdatePackageDto downloaded = await updater.DownloadAndVerifyPackageAsync(check.AvailableUpdate);
        Assert.True(File.Exists(downloaded.LocalFilePath));

        UpdateInstallLaunchResultDto applied = await updater.ApplyDownloadedUpdateAsync(downloaded);
        Assert.True(applied.LaunchedSuccessfully);
        Assert.Equal(downloaded.LocalFilePath, applied.StagedPackagePath);
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.OrdinalIgnoreCase);

        public void RegisterBytes(string url, byte[] bytes, string contentType = "application/octet-stream")
        {
            _routes[url] = () =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes)
                };
                resp.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
                resp.Content.Headers.ContentLength = bytes.LongLength;
                return resp;
            };
        }

        public void RegisterRedirect(string url, string location)
        {
            _routes[url] = () =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Redirect);
                resp.Headers.Location = new Uri(location);
                return resp;
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string key = request.RequestUri!.ToString();
            if (_routes.TryGetValue(key, out Func<HttpResponseMessage>? factory))
            {
                return Task.FromResult(factory());
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
