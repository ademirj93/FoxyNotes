namespace FoxyNotes.Application.Abstractions;

public interface IPreferenceRepository
{
    Task<string?> GetValueAsync(string key, CancellationToken ct = default);
    Task SetValueAsync(string key, string value, DateTimeOffset now, CancellationToken ct = default);
}
