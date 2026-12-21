using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using Xunit;

namespace FoxyNotes.UnitTests;

public sealed class DomainEntitiesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Notebook_Default_Cannot_Be_Archived()
    {
        var notebook = Notebook.Create("Geral", T0, isDefault: true);

        Assert.Throws<DomainException>(() => notebook.SetArchived(true, T0.AddMinutes(1)));
    }

    [Fact]
    public void Notebook_Invalid_HexColor_Should_Throw()
    {
        Assert.Throws<DomainException>(() => Notebook.Create("Trabalho", T0, colorHex: "azul"));
    }

    [Fact]
    public void Note_UpdateContent_Should_Increment_Version_And_Change_Hash_Only_When_Modified()
    {
        Guid notebookId = Guid.CreateVersion7();
        NoteDocument initialDoc = NoteDocument.FromPlainText("Texto inicial");
        var note = Note.Create(notebookId, "Ideias", initialDoc, T0);
        string initialHash = note.ContentHash;

        note.UpdateContent("Ideias", NoteDocument.FromPlainText("Texto inicial", initialDoc), T0.AddSeconds(10));
        Assert.Equal(1, note.Version);
        Assert.Equal(initialHash, note.ContentHash);

        note.UpdateContent("Ideias atualizadas", NoteDocument.FromPlainText("Novo texto", initialDoc), T0.AddSeconds(20));
        Assert.Equal(2, note.Version);
        Assert.NotEqual(initialHash, note.ContentHash);
    }

    [Fact]
    public void Note_SoftDelete_After_Sync_Should_Mark_PendingDelete()
    {
        var note = Note.Create(Guid.CreateVersion7(), "Nota", NoteDocument.Empty(), T0);
        note.MarkSynced(note.Version, note.ContentHash);

        note.SoftDelete(T0.AddMinutes(5));

        Assert.True(note.IsDeleted);
        Assert.Equal(SyncStatus.PendingDelete, note.SyncStatus);
        Assert.Equal(2, note.Version);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(Attachment.MaxSizeBytes + 1)]
    public void Attachment_Should_Enforce_5MB_Size_Limit(long sizeBytes)
    {
        Assert.Throws<DomainException>(() => Attachment.Create(
            Guid.CreateVersion7(),
            "foto.png",
            "stored.png",
            "image/png",
            sizeBytes,
            "abc123",
            AttachmentKind.Image,
            T0));
    }

    [Fact]
    public void Attachment_Should_Reject_Disallowed_Extension_And_Strip_Path_Traversal()
    {
        Assert.Throws<DomainException>(() => Attachment.Create(
            Guid.CreateVersion7(),
            "script.exe",
            "stored.exe",
            "application/octet-stream",
            1024,
            "abc123",
            AttachmentKind.File,
            T0));

        var valid = Attachment.Create(
            Guid.CreateVersion7(),
            "../../pasta/documento.pdf",
            "uuid-doc.pdf",
            "application/pdf",
            2048,
            "abc123",
            AttachmentKind.File,
            T0);

        Assert.Equal("documento.pdf", valid.OriginalFileName);
    }
}
