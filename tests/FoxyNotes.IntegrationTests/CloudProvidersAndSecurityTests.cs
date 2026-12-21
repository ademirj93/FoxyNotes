using System.Net;
using System.Net.Http;
using System.Text;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders;
using FoxyNotes.CloudProviders.Auth;
using FoxyNotes.CloudProviders.Resilience;
using FoxyNotes.Domain.Common;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class CloudProvidersAndSecurityTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private ServiceProvider _serviceProvider = null!;

    public CloudProvidersAndSecurityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FoxyNotesCloudTests", Guid.NewGuid().ToString("N"));
    }

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot });
        services.AddSingleton<IBrowserAuthLauncher, NoOpBrowserLauncher>();
        services.AddCloudProviders();

        _serviceProvider = services.BuildServiceProvider();
        await _serviceProvider.GetRequiredService<IAppInitializer>().InitializeAsync();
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
    public async Task SecureCredentialStore_Should_Encrypt_Secrets_On_Disk_Never_Plaintext()
    {
        ISecureCredentialStore store = _serviceProvider.GetRequiredService<ISecureCredentialStore>();
        const string secretKey = "cloud.google_drive.tokens";
        const string sensitiveToken = "ya29.super-secret-oauth-refresh-token-value";

        await store.SetSecretAsync(secretKey, sensitiveToken);

        string? retrieved = await store.GetSecretAsync(secretKey);
        Assert.Equal(sensitiveToken, retrieved);

        IReadOnlyList<string> keys = await store.ListKeysAsync("cloud.");
        Assert.Contains(secretKey, keys);

        // Verify stored file does NOT contain plaintext token
        string secretsDir = Path.Combine(_tempRoot, "secrets");
        foreach (string file in Directory.EnumerateFiles(secretsDir))
        {
            byte[] rawBytes = await File.ReadAllBytesAsync(file);
            string rawText = Encoding.UTF8.GetString(rawBytes);
            Assert.DoesNotContain(sensitiveToken, rawText, StringComparison.Ordinal);
        }

        await store.RemoveSecretAsync(secretKey);
        Assert.Null(await store.GetSecretAsync(secretKey));
    }

    [Fact]
    public async Task CloudAccountService_Should_Expose_All_Three_Providers_And_Require_ClientIds()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        ICloudAccountService cloudService = scope.ServiceProvider.GetRequiredService<ICloudAccountService>();

        IReadOnlyList<CloudAccountStatus> statuses = await cloudService.GetAllStatusesAsync();
        Assert.Equal(3, statuses.Count);
        Assert.Contains(statuses, s => s.Provider == CloudProviderKind.GoogleDrive && !s.IsConnected);
        Assert.Contains(statuses, s => s.Provider == CloudProviderKind.Dropbox && !s.IsConnected);
        Assert.Contains(statuses, s => s.Provider == CloudProviderKind.OneDrive && !s.IsConnected);
        Assert.Equal(CloudProviderKind.None, await cloudService.GetActiveProviderKindAsync());

        // Save OAuth config and verify round-trip
        await cloudService.SaveOAuthConfigurationAsync(new CloudOAuthOptions
        {
            GoogleClientId = "test-google-client-id"
        });
        CloudOAuthOptions loaded = await cloudService.GetOAuthConfigurationAsync();
        Assert.Equal("test-google-client-id", loaded.GoogleClientId);

        // Clear and verify explicit error when ClientId is missing
        await cloudService.SaveOAuthConfigurationAsync(new CloudOAuthOptions());
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FOXYNOTES_DROPBOX_APP_KEY")))
        {
            await Assert.ThrowsAsync<DomainException>(() => cloudService.ConnectAsync(CloudProviderKind.Dropbox));
        }
    }

    [Fact]
    public async Task Pkce_And_LoopbackOAuthListener_Should_Validate_State_And_Capture_Code()
    {
        string verifier = PkceHelper.GenerateCodeVerifier();
        string challenge = PkceHelper.ComputeS256CodeChallenge(verifier);
        string expectedState = PkceHelper.GenerateStateToken();

        Assert.DoesNotContain('=', verifier);
        Assert.DoesNotContain('=', challenge);
        Assert.NotEqual(verifier, challenge);

        int port = LoopbackOAuthListener.GetAvailableLoopbackPort();
        string redirectUri = $"http://127.0.0.1:{port}/callback/";
        using var http = new HttpClient();

        // Valid callback
        Task<HttpResponseMessage>? validRequestTask = null;
        OAuthCallbackResult result = await LoopbackOAuthListener.WaitForCallbackAsync(
            redirectUri,
            expectedState,
            TimeSpan.FromSeconds(10),
            _ =>
            {
                validRequestTask = http.GetAsync($"{redirectUri}?code=auth-code-123&state={expectedState}");
                return Task.CompletedTask;
            },
            new Uri("https://example.com/auth"),
            CancellationToken.None);

        Assert.NotNull(validRequestTask);
        HttpResponseMessage resp = await validRequestTask;
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("auth-code-123", result.Code);
        Assert.Equal(expectedState, result.State);

        // Invalid CSRF state must be rejected
        int port2 = LoopbackOAuthListener.GetAvailableLoopbackPort();
        string redirectUri2 = $"http://127.0.0.1:{port2}/callback/";
        Task<HttpResponseMessage>? forgedRequestTask = null;
        await Assert.ThrowsAsync<DomainException>(() =>
            LoopbackOAuthListener.WaitForCallbackAsync(
                redirectUri2,
                expectedState,
                TimeSpan.FromSeconds(10),
                _ =>
                {
                    forgedRequestTask = http.GetAsync($"{redirectUri2}?code=auth-code-123&state=forged-state");
                    return Task.CompletedTask;
                },
                new Uri("https://example.com/auth"),
                CancellationToken.None));

        Assert.NotNull(forgedRequestTask);
        HttpResponseMessage forgedResp = await forgedRequestTask;
        Assert.Equal(HttpStatusCode.BadRequest, forgedResp.StatusCode);
    }

    [Fact]
    public async Task CloudRetryPolicy_Should_Retry_Transient_Errors_And_Propagate_NonTransient()
    {
        int attempts = 0;
        string result = await CloudRetryPolicy.ExecuteAsync(
            _ =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new HttpRequestException("Transient network hiccup");
                }

                return Task.FromResult("ok");
            },
            ex => ex is HttpRequestException ? TimeSpan.FromMilliseconds(5) : null,
            NullLogger.Instance,
            maxAttempts: 4);

        Assert.Equal("ok", result);
        Assert.Equal(3, attempts);

        int nonTransientAttempts = 0;
        await Assert.ThrowsAsync<CloudConcurrencyException>(() =>
            CloudRetryPolicy.ExecuteAsync(
                _ =>
                {
                    nonTransientAttempts++;
                    throw new CloudConcurrencyException("ETag mismatch");
                },
                ex => ex is HttpRequestException ? TimeSpan.FromMilliseconds(5) : null,
                NullLogger.Instance,
                maxAttempts: 4));

        Assert.Equal(1, nonTransientAttempts);
    }

    private sealed class NoOpBrowserLauncher : IBrowserAuthLauncher
    {
        public Task OpenSystemBrowserAsync(Uri authorizationUri, CancellationToken ct = default) => Task.CompletedTask;
    }
}
