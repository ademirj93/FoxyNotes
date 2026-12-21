using System.IO.Compression;
using System.Text;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure.Storage;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class FileSignatureValidatorTests
{
    [Fact]
    public void ValidateFileContent_Should_Accept_Valid_Formats()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        byte[] jpg = [0xFF, 0xD8, 0xFF, 0xE0];
        byte[] webp = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];
        byte[] pdf = "%PDF-1.7\n"u8.ToArray();
        byte[] txt = "Texto UTF-8 válido com acentuação: çãõ"u8.ToArray();
        byte[] zip = CreateZipBytes(("hello.txt", "world"));
        byte[] docx = CreateZipBytes(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w:document/>"));
        byte[] xlsx = CreateZipBytes(("[Content_Types].xml", "<Types/>"), ("xl/workbook.xml", "<workbook/>"));

        Assert.Equal(AttachmentKind.Image, FileSignatureValidator.ValidateFileContent("a.png", png).Kind);
        Assert.Equal(AttachmentKind.Image, FileSignatureValidator.ValidateFileContent("b.jpg", jpg).Kind);
        Assert.Equal(AttachmentKind.Image, FileSignatureValidator.ValidateFileContent("c.jpeg", jpg).Kind);
        Assert.Equal(AttachmentKind.Image, FileSignatureValidator.ValidateFileContent("d.webp", webp).Kind);
        Assert.Equal(AttachmentKind.File, FileSignatureValidator.ValidateFileContent("e.pdf", pdf).Kind);
        Assert.Equal(AttachmentKind.File, FileSignatureValidator.ValidateFileContent("f.txt", txt).Kind);
        Assert.Equal(AttachmentKind.File, FileSignatureValidator.ValidateFileContent("g.zip", zip).Kind);
        Assert.Equal(AttachmentKind.File, FileSignatureValidator.ValidateFileContent("h.docx", docx).Kind);
        Assert.Equal(AttachmentKind.File, FileSignatureValidator.ValidateFileContent("i.xlsx", xlsx).Kind);
    }

    [Fact]
    public void ValidateFileContent_Should_Reject_Spoofed_Signatures_And_Binary_Txt()
    {
        byte[] fakeExecutable = "MZ\x90\x00This is an exe"u8.ToArray();
        byte[] binaryTxt = [0x41, 0x00, 0x42];
        byte[] invalidUtf8 = [0xFF, 0xFE, 0xFD];
        byte[] plainZipRenamedToDocx = CreateZipBytes(("random.txt", "not office"));

        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("malware.png", fakeExecutable));
        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("malware.pdf", fakeExecutable));
        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("fake.txt", binaryTxt));
        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("bad.txt", invalidUtf8));
        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("fake.docx", plainZipRenamedToDocx));
        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("script.exe", fakeExecutable));
    }

    [Fact]
    public void ValidateFileContent_Should_Enforce_5MB_Maximum_Size()
    {
        byte[] exactLimit = new byte[Attachment.MaxSizeBytes];
        exactLimit[0] = 0x25; // %PDF-
        exactLimit[1] = 0x50;
        exactLimit[2] = 0x44;
        exactLimit[3] = 0x46;
        exactLimit[4] = 0x2D;

        ValidatedFileMetadata valid = FileSignatureValidator.ValidateFileContent("limite.pdf", exactLimit);
        Assert.Equal("application/pdf", valid.ContentType);

        byte[] overLimit = new byte[Attachment.MaxSizeBytes + 1];
        overLimit[0] = 0x25;
        overLimit[1] = 0x50;
        overLimit[2] = 0x44;
        overLimit[3] = 0x46;
        overLimit[4] = 0x2D;

        Assert.Throws<DomainException>(() => FileSignatureValidator.ValidateFileContent("grande.pdf", overLimit));
    }

    private static byte[] CreateZipBytes(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(name);
                using Stream s = entry.Open();
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        }

        return ms.ToArray();
    }
}
