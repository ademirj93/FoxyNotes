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

        _httpHandler.RegisterBytes("https://updates.foxynotes.example/manifest.json", Encoding.UTF8.GetBytes(manifestJson), "application/json");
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
