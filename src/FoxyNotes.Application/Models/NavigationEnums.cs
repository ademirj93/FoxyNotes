namespace FoxyNotes.Application.Models;

public enum NoteSectionFilter
{
    All = 0,
    Favorites = 1,
    Recent = 2,
    Archived = 3,
    Notebook = 4,
    Tag = 5
}

public enum NotesViewMode
{
    CompactList = 0,
    DetailedList = 1,
    CardGrid = 2
}

public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum NotebookDeleteMode
{
    MoveNotesToAnotherNotebook = 0,
    DeleteNotesWithNotebook = 1
}

public sealed record NoteFilterCriteria(
    NoteSectionFilter Section = NoteSectionFilter.All,
    Guid? NotebookId = null,
    IReadOnlyList<Guid>? TagIds = null,
    bool OnlyFavorites = false,
    DateTimeOffset? CreatedFrom = null,
    DateTimeOffset? CreatedTo = null,
    DateTimeOffset? UpdatedFrom = null,
    DateTimeOffset? UpdatedTo = null,
    string? SearchQuery = null,
    int RecentLimit = 25);
