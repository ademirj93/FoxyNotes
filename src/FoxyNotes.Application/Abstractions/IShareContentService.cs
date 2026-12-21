namespace FoxyNotes.Application.Abstractions;

public interface IShareContentService
{
    Task<bool> ShareNoteAsync(string title, string plainText, CancellationToken ct = default);
}
