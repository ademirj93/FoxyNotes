using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Infrastructure.Security;

internal sealed class OsProtectedCredentialStore : ISecureCredentialStore, IDisposable
{
    private static readonly byte[] DpapiEntropy = "FoxyNotes.CredentialStore.v1"u8.ToArray();

    private readonly string _secretsDirectory;
    private readonly ILogger<OsProtectedCredentialStore> _logger;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public OsProtectedCredentialStore(
        LocalStoragePathProvider paths,
        ILogger<OsProtectedCredentialStore> logger)
    {
        _secretsDirectory = Path.Combine(paths.DataRootDirectory, "secrets");
        _logger = logger;
    }

    public async Task SetSecretAsync(string key, string secretValue, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secretValue);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (OperatingSystem.IsLinux() && await TryStoreWithSecretToolAsync(key, secretValue, ct).ConfigureAwait(false))
            {
                await WriteKeyIndexMarkerAsync(key, ct).ConfigureAwait(false);
                return;
            }

            EnsureSecretsDirectory();
            byte[] plainBytes = Encoding.UTF8.GetBytes(secretValue);
            byte[] protectedBytes = OperatingSystem.IsWindows()
                ? ProtectWithDpapi(plainBytes)
                : await ProtectWithAesGcmAsync(plainBytes, ct).ConfigureAwait(false);

            string targetPath = GetSafeSecretFilePath(key);
            string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(tempPath, protectedBytes, ct).ConfigureAwait(false);
            RestrictPosixPermissionsIfUnix(tempPath);
            File.Move(tempPath, targetPath, overwrite: true);
            RestrictPosixPermissionsIfUnix(targetPath);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<string?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                string? fromKeyring = await TryLookupWithSecretToolAsync(key, ct).ConfigureAwait(false);
                if (fromKeyring is not null)
                {
                    return fromKeyring;
                }
            }

            string targetPath = GetSafeSecretFilePath(key);
            if (!File.Exists(targetPath))
            {
                return null;
            }

            byte[] protectedBytes = await File.ReadAllBytesAsync(targetPath, ct).ConfigureAwait(false);
            byte[] plainBytes = OperatingSystem.IsWindows()
                ? UnprotectWithDpapi(protectedBytes)
                : await UnprotectWithAesGcmAsync(protectedBytes, ct).ConfigureAwait(false);

            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "Failed to decrypt credential for key {KeyHash}.", HashKeyForLog(key));
            return null;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task RemoveSecretAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                await TryClearWithSecretToolAsync(key, ct).ConfigureAwait(false);
            }

            string targetPath = GetSafeSecretFilePath(key);
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            string markerPath = GetSafeMarkerFilePath(key);
            if (File.Exists(markerPath))
            {
                File.Delete(markerPath);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<IReadOnlyList<string>> ListKeysAsync(string? prefix = null, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(_secretsDirectory))
            {
                return [];
            }

            var keys = new List<string>();
            foreach (string file in Directory.EnumerateFiles(_secretsDirectory, "*.sec"))
            {
                string encoded = Path.GetFileNameWithoutExtension(file);
                string decoded = DecodeKey(encoded);
                if (string.IsNullOrEmpty(prefix) || decoded.StartsWith(prefix, StringComparison.Ordinal))
                {
                    keys.Add(decoded);
                }
            }

            foreach (string marker in Directory.EnumerateFiles(_secretsDirectory, "*.idx"))
            {
                string encoded = Path.GetFileNameWithoutExtension(marker);
                string decoded = DecodeKey(encoded);
                if ((string.IsNullOrEmpty(prefix) || decoded.StartsWith(prefix, StringComparison.Ordinal)) &&
                    !keys.Contains(decoded, StringComparer.Ordinal))
                {
                    keys.Add(decoded);
                }
            }

            return keys;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Dispose() => _ioLock.Dispose();

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWithDpapi(byte[] plainBytes) =>
        ProtectedData.Protect(plainBytes, DpapiEntropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWithDpapi(byte[] protectedBytes) =>
        ProtectedData.Unprotect(protectedBytes, DpapiEntropy, DataProtectionScope.CurrentUser);

    private async Task<byte[]> ProtectWithAesGcmAsync(byte[] plainBytes, CancellationToken ct)
    {
        byte[] keyBytes = await GetOrCreateMasterKeyAsync(ct).ConfigureAwait(false);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plainBytes.Length];

        using var aes = new AesGcm(keyBytes, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag, DpapiEntropy);

        byte[] output = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, output, 0, 12);
        Buffer.BlockCopy(tag, 0, output, 12, 16);
        Buffer.BlockCopy(cipher, 0, output, 28, cipher.Length);
        return output;
    }

    private async Task<byte[]> UnprotectWithAesGcmAsync(byte[] packed, CancellationToken ct)
    {
        if (packed.Length < 28)
        {
            throw new CryptographicException("Corrupted credential payload.");
        }

        byte[] keyBytes = await GetOrCreateMasterKeyAsync(ct).ConfigureAwait(false);
        ReadOnlySpan<byte> span = packed;
        ReadOnlySpan<byte> nonce = span[..12];
        ReadOnlySpan<byte> tag = span.Slice(12, 16);
        ReadOnlySpan<byte> cipher = span[28..];
        byte[] plain = new byte[cipher.Length];

        using var aes = new AesGcm(keyBytes, 16);
        aes.Decrypt(nonce, cipher, tag, plain, DpapiEntropy);
        return plain;
    }

    private async Task<byte[]> GetOrCreateMasterKeyAsync(CancellationToken ct)
    {
        EnsureSecretsDirectory();
        string keyFile = Path.Combine(_secretsDirectory, ".vault.key");
        if (File.Exists(keyFile))
        {
            byte[] existing = await File.ReadAllBytesAsync(keyFile, ct).ConfigureAwait(false);
            if (existing.Length == 32)
            {
                return existing;
            }
        }

        byte[] newKey = RandomNumberGenerator.GetBytes(32);
        await File.WriteAllBytesAsync(keyFile, newKey, ct).ConfigureAwait(false);
        RestrictPosixPermissionsIfUnix(keyFile);
        return newKey;
    }

    private void EnsureSecretsDirectory()
    {
        Directory.CreateDirectory(_secretsDirectory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_secretsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void RestrictPosixPermissionsIfUnix(string filePath)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(filePath))
        {
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private string GetSafeSecretFilePath(string key) =>
        Path.Combine(_secretsDirectory, $"{EncodeKey(key)}.sec");

    private string GetSafeMarkerFilePath(string key) =>
        Path.Combine(_secretsDirectory, $"{EncodeKey(key)}.idx");

    private async Task WriteKeyIndexMarkerAsync(string key, CancellationToken ct)
    {
        EnsureSecretsDirectory();
        string marker = GetSafeMarkerFilePath(key);
        await File.WriteAllTextAsync(marker, "keyring", ct).ConfigureAwait(false);
        RestrictPosixPermissionsIfUnix(marker);
    }

    private static string EncodeKey(string key) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(key))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string DecodeKey(string encoded)
    {
        string padded = encoded.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }

        byte[] bytes = Convert.FromBase64String(padded);
        return Encoding.UTF8.GetString(bytes);
    }

    private static string HashKeyForLog(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8];

    private static async Task<bool> TryStoreWithSecretToolAsync(string key, string value, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("store");
            psi.ArgumentList.Add("--label=FoxyNotes Cloud Token");
            psi.ArgumentList.Add("application");
            psi.ArgumentList.Add("FoxyNotes");
            psi.ArgumentList.Add("key");
            psi.ArgumentList.Add(key);

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            await proc.StandardInput.WriteAsync(value).ConfigureAwait(false);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string?> TryLookupWithSecretToolAsync(string key, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("lookup");
            psi.ArgumentList.Add("application");
            psi.ArgumentList.Add("FoxyNotes");
            psi.ArgumentList.Add("key");
            psi.ArgumentList.Add(key);

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            string output = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0 && !string.IsNullOrEmpty(output) ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task TryClearWithSecretToolAsync(string key, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("clear");
            psi.ArgumentList.Add("application");
            psi.ArgumentList.Add("FoxyNotes");
            psi.ArgumentList.Add("key");
            psi.ArgumentList.Add(key);

            using Process? proc = Process.Start(psi);
            if (proc is not null)
            {
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }
}
