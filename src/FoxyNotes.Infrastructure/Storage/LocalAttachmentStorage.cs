using System.Security.Cryptography;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Infrastructure.Storage;

internal sealed class LocalAttachmentStorage : IAttachmentStorage
{
    private readonly LocalStoragePathProvider _paths;

    public LocalAttachmentStorage(LocalStoragePathProvider paths)
    {
        _paths = paths;
    }

    public async Task<StoredAttachmentResult> SaveAsync(
        Guid attachmentId,
        string originalFileName,
        Stream contentStream,
        CancellationToken ct = default)
    {
        byte[] buffer = await ReadBoundedAsync(contentStream, Attachment.MaxSizeBytes, ct).ConfigureAwait(false);
        ValidatedFileMetadata validated = FileSignatureValidator.ValidateFileContent(originalFileName, buffer);

        string storedFileName = $"{attachmentId:N}{validated.Extension}";
        string targetPath = ResolveSafeFilePath(validated.Kind, storedFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, buffer, ct).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
            throw;
        }

        string sha256 = Convert.ToHexStringLower(SHA256.HashData(buffer));

        return new StoredAttachmentResult(
            validated.SafeFileName,
            storedFileName,
            validated.ContentType,
            buffer.LongLength,
            sha256,
            validated.Kind,
            targetPath);
    }

    public string ResolveSafeFilePath(AttachmentKind kind, string storedFileName)
    {
        string subFolder = kind == AttachmentKind.Image ? "images" : "files";
        string folderFull = Path.GetFullPath(Path.Combine(_paths.AttachmentsDirectory, subFolder));
        string safeFile = Path.GetFileName(storedFileName);
        string candidate = Path.GetFullPath(Path.Combine(folderFull, safeFile));

        if (!candidate.StartsWith(folderFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new DomainException("Caminho de anexo inválido.");
        }

        return candidate;
    }

    public void DeleteIfExists(AttachmentKind kind, string storedFileName)
    {
        string path = ResolveSafeFilePath(kind, storedFileName);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, long maxSizeBytes, CancellationToken ct)
    {
        if (stream.CanSeek && stream.Length > maxSizeBytes)
        {
            throw new DomainException("O arquivo excede o limite máximo permitido de 5 MB.");
        }

        using var ms = new MemoryStream();
        byte[] chunk = new byte[81920];
        long totalRead = 0;

        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxSizeBytes)
            {
                throw new DomainException("O arquivo excede o limite máximo permitido de 5 MB.");
            }

            ms.Write(chunk, 0, read);
        }

        return ms.ToArray();
    }
}
