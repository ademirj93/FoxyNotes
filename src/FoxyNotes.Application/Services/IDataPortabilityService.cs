using FoxyNotes.Application.Models;

namespace FoxyNotes.Application.Services;

public interface IDataPortabilityService
{
    Task<BackupResultDto> CreateBackupAsync(CancellationToken ct = default);
    Task ExportToZipAsync(Stream destinationStream, CancellationToken ct = default);
    Task<ImportResultDto> ImportFromZipAsync(Stream sourceStream, CancellationToken ct = default);
}
