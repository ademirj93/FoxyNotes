namespace FoxyNotes.Application.Abstractions;

public interface IAppInitializer
{
    Task InitializeAsync(CancellationToken ct = default);
}
