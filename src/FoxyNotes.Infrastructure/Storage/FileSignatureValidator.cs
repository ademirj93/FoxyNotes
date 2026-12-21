using System.IO.Compression;
using System.Text;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Infrastructure.Storage;

public sealed record ValidatedFileMetadata(
    string SafeFileName,
    string Extension,
    string ContentType,
    AttachmentKind Kind);

public static class FileSignatureValidator
{
    public static ValidatedFileMetadata ValidateFileContent(string originalFileName, ReadOnlySpan<byte> content)
    {
        if (string.IsNullOrWhiteSpace(originalFileName))
        {
            throw new DomainException("Nome de arquivo inválido.");
        }

        string safeName = Path.GetFileName(originalFileName.Trim());
        string ext = Path.GetExtension(safeName).ToLowerInvariant();

        if (string.IsNullOrEmpty(ext) || !Attachment.AllowedExtensions.Contains(ext))
        {
            throw new DomainException($"Formato '{ext}' não permitido. Formatos aceitos: PNG, JPG, JPEG, WEBP, PDF, TXT, DOCX, XLSX e ZIP.");
        }

        if (content.Length == 0)
        {
            throw new DomainException("O arquivo está vazio.");
        }

        if (content.Length > Attachment.MaxSizeBytes)
        {
            throw new DomainException("O arquivo excede o limite máximo permitido de 5 MB.");
        }

        bool isValidSignature = ext switch
        {
            ".png" => HasPrefix(content, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            ".jpg" or ".jpeg" => HasPrefix(content, [0xFF, 0xD8, 0xFF]),
            ".webp" => content.Length >= 12 &&
                       HasPrefix(content, [0x52, 0x49, 0x46, 0x46]) &&
                       content[8..12].SequenceEqual("WEBP"u8),
            ".pdf" => HasPrefix(content, [0x25, 0x50, 0x44, 0x46, 0x2D]), // %PDF-
            ".txt" => IsValidPlainText(content),
            ".zip" => IsValidZipArchive(content, requiredPrefix: null),
            ".docx" => IsValidZipArchive(content, requiredPrefix: "word/"),
            ".xlsx" => IsValidZipArchive(content, requiredPrefix: "xl/"),
            _ => false
        };

        if (!isValidSignature)
        {
            throw new DomainException($"O conteúdo real do arquivo não corresponde ao formato '{ext}'.");
        }

        return ext switch
        {
            ".png" => new(safeName, ext, "image/png", AttachmentKind.Image),
            ".jpg" or ".jpeg" => new(safeName, ext, "image/jpeg", AttachmentKind.Image),
            ".webp" => new(safeName, ext, "image/webp", AttachmentKind.Image),
            ".pdf" => new(safeName, ext, "application/pdf", AttachmentKind.File),
            ".txt" => new(safeName, ext, "text/plain", AttachmentKind.File),
            ".docx" => new(safeName, ext, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", AttachmentKind.File),
            ".xlsx" => new(safeName, ext, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", AttachmentKind.File),
            ".zip" => new(safeName, ext, "application/zip", AttachmentKind.File),
            _ => throw new DomainException($"Formato '{ext}' não suportado.")
        };
    }

    private static bool HasPrefix(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix) =>
        data.Length >= prefix.Length && data[..prefix.Length].SequenceEqual(prefix);

    private static bool IsValidPlainText(ReadOnlySpan<byte> data)
    {
        // Reject binary NUL bytes and disallowed control characters (allow \t, \r, \n)
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == 0x00)
            {
                return false;
            }
        }

        try
        {
            ReadOnlySpan<byte> payload = data;
            if (payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF)
            {
                payload = payload[3..];
            }

            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            _ = utf8Strict.GetCharCount(payload);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool IsValidZipArchive(ReadOnlySpan<byte> data, string? requiredPrefix)
    {
        if (!HasPrefix(data, [0x50, 0x4B, 0x03, 0x04]) && !HasPrefix(data, [0x50, 0x4B, 0x05, 0x06]))
        {
            return false;
        }

        try
        {
            using var ms = new MemoryStream(data.ToArray(), writable: false);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

            if (requiredPrefix is null)
            {
                return true;
            }

            bool hasContentTypes = false;
            bool hasOfficeRoot = false;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.Equals(entry.FullName, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasContentTypes = true;
                }

                if (entry.FullName.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    hasOfficeRoot = true;
                }

                if (hasContentTypes && hasOfficeRoot)
                {
                    return true;
                }
            }

            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
