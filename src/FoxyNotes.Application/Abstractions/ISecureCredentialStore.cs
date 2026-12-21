namespace FoxyNotes.Application.Abstractions;

public interface ISecureCredentialStore
{
    Task SetSecretAsync(string key, string secretValue, CancellationToken ct = default);
    Task<string?> GetSecretAsync(string key, CancellationToken ct = default);
    Task RemoveSecretAsync(string key, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListKeysAsync(string? prefix = null, CancellationToken ct = default);
}
