using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.Application.Models;

public sealed record TagSummaryDto(
    Guid Id,
    string Name,
    string ColorHex,
    string IconKey,
    IconType IconType,
    int NoteCount = 0);

public sealed record NotebookSummaryDto(
    Guid Id,
    string Name,
    string? Description,
    string IconKey,
    IconType IconType,
    string ColorHex,
    bool IsArchived,
    bool IsDefault,
    int NoteCount,
    DateTimeOffset UpdatedAt);

public sealed record NoteSummaryDto(
    Guid Id,
    Guid NotebookId,
    string NotebookName,
    string NotebookColorHex,
    string Title,
    string PlainTextPreview,
    string IconKey,
    IconType IconType,
    bool IsFavorite,
    bool IsArchived,
    bool IsPinned,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<TagSummaryDto> Tags);

public sealed record NoteDetailDto(
    Guid Id,
    Guid NotebookId,
    string NotebookName,
    string NotebookColorHex,
    string Title,
    NoteDocument Document,
    string IconKey,
    IconType IconType,
    bool IsFavorite,
    bool IsArchived,
    bool IsPinned,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Version,
    SyncStatus SyncStatus,
    IReadOnlyList<TagSummaryDto> Tags);

public sealed record NoteSectionCountsDto(
    int AllCount,
    int FavoritesCount,
    int RecentCount,
    int ArchivedCount);

public sealed record StorageInfoDto(
    string DataRootDirectory,
    string DatabaseFilePath,
    long TotalUsedBytes);
