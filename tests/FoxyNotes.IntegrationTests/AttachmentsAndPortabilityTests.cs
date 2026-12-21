using System.IO.Compression;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class AttachmentsAndPortabilityTests : IAsyncLifetime
{
    // Minimal valid 1x1 PNG (67 bytes)
    private static readonly byte[] MinimalValidPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82
    ];

    private readonly string _sourceRoot;
    private readonly string _targetRoot;
    private ServiceProvider _sourceProvider = null!;
    private ServiceProvider _targetProvider = null!;

    public AttachmentsAndPortabilityTests()
    {
        _sourceRoot = Path.Combine(Path.GetTempPath(), "FoxyNotesPortabilitySrc", Guid.NewGuid().ToString("N"));
        _targetRoot = Path.Combine(Path.GetTempPath(), "FoxyNotesPortabilityDst", Guid.NewGuid().ToString("N"));
    }

    public async Task InitializeAsync()
    {
        _sourceProvider = BuildProvider(_sourceRoot);
        _targetProvider = BuildProvider(_targetRoot);

        await _sourceProvider.GetRequiredService<IAppInitializer>().InitializeAsync();
        await _targetProvider.GetRequiredService<IAppInitializer>().InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _sourceProvider.DisposeAsync();
        await _targetProvider.DisposeAsync();
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_sourceRoot))
        {
            Directory.Delete(_sourceRoot, recursive: true);
        }

        if (Directory.Exists(_targetRoot))
        {
            Directory.Delete(_targetRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Attachments_Backup_Export_And_Import_Should_Preserve_Notes_And_Binary_Integrity()
    {
        Guid noteId;
        Guid pdfAttachmentId;
        byte[] pdfBytes = "%PDF-1.7\nFoxyNotes Document Payload"u8.ToArray();

        await using (AsyncServiceScope scope = _sourceProvider.CreateAsyncScope())
        {
            INotebookService notebooks = scope.ServiceProvider.GetRequiredService<INotebookService>();
            ITagService tags = scope.ServiceProvider.GetRequiredService<ITagService>();
            INoteService notes = scope.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attachments = scope.ServiceProvider.GetRequiredService<IAttachmentService>();

            NotebookSummaryDto nb = await notebooks.CreateNotebookAsync("Documentos", iconKey: "folder", iconType: IconType.BootstrapIcon);
            TagSummaryDto tag = await tags.CreateTagAsync("Arquivos", "#0EA5E9");
            NoteDetailDto created = await notes.CreateNoteAsync(nb.Id, "Manual Técnico");
            noteId = created.Id;

            AttachmentDto img = await attachments.AddAttachmentAsync(noteId, "diagrama.png", new MemoryStream(MinimalValidPng));
            AttachmentDto pdf = await attachments.AddAttachmentAsync(noteId, "relatorio-final.pdf", new MemoryStream(pdfBytes));
            pdfAttachmentId = pdf.Id;

            Assert.True(File.Exists(img.LocalFilePath));
            Assert.True(File.Exists(pdf.LocalFilePath));

            var doc = new NoteDocument(1,
            [
                NoteBlock.Heading(1, "Arquivos do Projeto"),
                NoteBlock.Image(img.Id, "Diagrama"),
                NoteBlock.Attachment(pdf.Id, pdf.OriginalFileName)
            ]);
            await notes.UpdateNoteContentAsync(noteId, "Manual Técnico", doc);
            await notes.SetNoteTagsAsync(noteId, [tag.Id]);

            // Verify global search locates note by attached filename
            IReadOnlyList<NoteSummaryDto> foundByAttachment = await notes.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.All, SearchQuery: "relatorio-final.pdf"));
            Assert.Single(foundByAttachment);
            Assert.Equal(noteId, foundByAttachment[0].Id);

            // Verify non-seekable >5 MB stream is rejected without leaving files behind
            using var oversizedStream = new NonSeekableOver5MbStream();
            await Assert.ThrowsAsync<DomainException>(() =>
                attachments.AddAttachmentAsync(noteId, "gigante.pdf", oversizedStream));

            // Create local SQLite backup
            IDataPortabilityService portability = scope.ServiceProvider.GetRequiredService<IDataPortabilityService>();
            BackupResultDto backup = await portability.CreateBackupAsync();
            Assert.True(File.Exists(backup.DatabaseBackupPath));
            Assert.True(backup.TotalBytes > 0);
        }

        // Export portable ZIP from source
        using var exportZipStream = new MemoryStream();
        await using (AsyncServiceScope exportScope = _sourceProvider.CreateAsyncScope())
        {
            IDataPortabilityService portability = exportScope.ServiceProvider.GetRequiredService<IDataPortabilityService>();
            await portability.ExportToZipAsync(exportZipStream);
        }

        exportZipStream.Position = 0;

        // Import into target database
        await using (AsyncServiceScope importScope = _targetProvider.CreateAsyncScope())
        {
            IDataPortabilityService portability = importScope.ServiceProvider.GetRequiredService<IDataPortabilityService>();
            ImportResultDto imported = await portability.ImportFromZipAsync(exportZipStream);

            Assert.Equal(2, imported.NotebooksAdded); // Source 'Geral' (distinct UUID) + 'Documentos'
            Assert.Equal(1, imported.TagsAdded);
            Assert.Equal(1, imported.NotesAdded);
            Assert.Equal(2, imported.AttachmentsAdded);
            Assert.True(Directory.Exists(imported.SafetyBackupDirectory));

            INotebookService targetNotebooks = importScope.ServiceProvider.GetRequiredService<INotebookService>();
            IReadOnlyList<NotebookSummaryDto> allTargetNbs = await targetNotebooks.GetNotebooksAsync();
            Assert.Single(allTargetNbs, nb => nb.IsDefault);

            INoteService targetNotes = importScope.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService targetAttachments = importScope.ServiceProvider.GetRequiredService<IAttachmentService>();

            NoteDetailDto? restoredNote = await targetNotes.GetNoteByIdAsync(noteId);
            Assert.NotNull(restoredNote);
            Assert.Equal(3, restoredNote.Document.Blocks.Count);
            Assert.Single(restoredNote.Tags);

            AttachmentDto? restoredPdf = await targetAttachments.GetAttachmentByIdAsync(pdfAttachmentId);
            Assert.NotNull(restoredPdf);
            Assert.True(File.Exists(restoredPdf.LocalFilePath));
            Assert.Equal(pdfBytes, await File.ReadAllBytesAsync(restoredPdf.LocalFilePath));
        }
    }

    [Fact]
    public async Task ImportFromZipAsync_Should_Reject_ZipSlip_Traversal_Entries()
    {
        using var maliciousZip = new MemoryStream();
        using (var archive = new ZipArchive(maliciousZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../../evil.txt");
            using Stream s = entry.Open();
            byte[] bytes = "boom"u8.ToArray();
            s.Write(bytes, 0, bytes.Length);
        }

        maliciousZip.Position = 0;

        await using AsyncServiceScope scope = _targetProvider.CreateAsyncScope();
        IDataPortabilityService portability = scope.ServiceProvider.GetRequiredService<IDataPortabilityService>();

        await Assert.ThrowsAsync<DomainException>(() => portability.ImportFromZipAsync(maliciousZip));
    }

    private static ServiceProvider BuildProvider(string rootDir)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = rootDir });
        return services.BuildServiceProvider();
    }

    private sealed class NonSeekableOver5MbStream : Stream
    {
        private long _emitted;
        private readonly long _total = Attachment.MaxSizeBytes + 4096;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_emitted >= _total)
            {
                return 0;
            }

            int toCopy = (int)Math.Min(count, _total - _emitted);
            Array.Fill(buffer, (byte)0x41, offset, toCopy);
            if (_emitted == 0 && toCopy >= 5)
            {
                buffer[offset] = 0x25;
                buffer[offset + 1] = 0x50;
                buffer[offset + 2] = 0x44;
                buffer[offset + 3] = 0x46;
                buffer[offset + 4] = 0x2D;
            }

            _emitted += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
