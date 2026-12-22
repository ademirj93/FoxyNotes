using System.Data.Common;
using System.Text;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FoxyNotes.Infrastructure.Persistence.Repositories;

internal sealed class NoteRepository : INoteRepository
{
    private readonly FoxyNotesDbContext _dbContext;

    public NoteRepository(FoxyNotesDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<Note>> QueryAsync(NoteFilterCriteria criteria, CancellationToken ct = default)
    {
        HashSet<Guid>? ftsMatchIds = await ResolveFtsMatchIdsAsync(criteria, ct).ConfigureAwait(false);
        return await BuildFilteredNotesQuery(criteria, ftsMatchIds)
            .Include(n => n.Notebook)
            .Include(n => n.NoteTags.Where(nt => nt.DeletedAt == null))
                .ThenInclude(nt => nt.Tag)
            .AsSplitQuery()
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<NoteSummaryDto>> QuerySummariesAsync(NoteFilterCriteria criteria, CancellationToken ct = default)
    {
        HashSet<Guid>? ftsMatchIds = await ResolveFtsMatchIdsAsync(criteria, ct).ConfigureAwait(false);
        var rows = await BuildFilteredNotesQuery(criteria, ftsMatchIds)
            .Select(n => new
            {
                n.Id,
                n.NotebookId,
                NotebookName = n.Notebook != null ? n.Notebook.Name : string.Empty,
                NotebookColorHex = n.Notebook != null ? n.Notebook.ColorHex : Notebook.DefaultColorHex,
                n.Title,
                n.PlainTextPreview,
                n.IconKey,
                n.IconType,
                n.IsFavorite,
                n.IsArchived,
                n.IsPinned,
                n.CreatedAt,
                n.UpdatedAt,
                Tags = n.NoteTags
                    .Where(nt => nt.DeletedAt == null && nt.Tag != null && nt.Tag.DeletedAt == null)
                    .Select(nt => new
                    {
                        nt.Tag!.Id,
                        nt.Tag.Name,
                        nt.Tag.ColorHex,
                        nt.Tag.IconKey,
                        nt.Tag.IconType
                    })
                    .ToList()
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows.Select(r => new NoteSummaryDto(
                r.Id,
                r.NotebookId,
                r.NotebookName,
                r.NotebookColorHex,
                r.Title,
                r.PlainTextPreview,
                r.IconKey,
                r.IconType,
                r.IsFavorite,
                r.IsArchived,
                r.IsPinned,
                r.CreatedAt,
                r.UpdatedAt,
                r.Tags
                    .Select(t => new TagSummaryDto(t.Id, t.Name, t.ColorHex, t.IconKey, t.IconType))
                    .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList()))
            .ToList();
    }

    private async Task<HashSet<Guid>?> ResolveFtsMatchIdsAsync(NoteFilterCriteria criteria, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(criteria.SearchQuery)
            ? null
            : await SearchFtsIdsAsync(criteria.SearchQuery.Trim(), ct).ConfigureAwait(false);

    private IQueryable<Note> BuildFilteredNotesQuery(NoteFilterCriteria criteria, HashSet<Guid>? ftsMatchIds)
    {
        IQueryable<Note> query = _dbContext.Notes
            .AsNoTracking()
            .Where(n => n.DeletedAt == null);

        query = criteria.Section switch
        {
            NoteSectionFilter.Favorites => query.Where(n => n.IsFavorite && !n.IsArchived),
            NoteSectionFilter.Archived => query.Where(n => n.IsArchived),
            NoteSectionFilter.Recent => query.Where(n => !n.IsArchived),
            _ => query.Where(n => !n.IsArchived)
        };

        if (criteria.NotebookId.HasValue)
        {
            Guid notebookId = criteria.NotebookId.Value;
            query = query.Where(n => n.NotebookId == notebookId);
        }

        if (criteria.TagIds is { Count: > 0 })
        {
            foreach (Guid tagId in criteria.TagIds)
            {
                Guid capturedTagId = tagId;
                query = query.Where(n => n.NoteTags.Any(nt => nt.DeletedAt == null && nt.TagId == capturedTagId));
            }
        }

        if (criteria.OnlyFavorites)
        {
            query = query.Where(n => n.IsFavorite);
        }

        if (criteria.CreatedFrom.HasValue)
        {
            DateTimeOffset from = criteria.CreatedFrom.Value;
            query = query.Where(n => n.CreatedAt >= from);
        }

        if (criteria.CreatedTo.HasValue)
        {
            DateTimeOffset to = criteria.CreatedTo.Value;
            query = query.Where(n => n.CreatedAt <= to);
        }

        if (criteria.UpdatedFrom.HasValue)
        {
            DateTimeOffset from = criteria.UpdatedFrom.Value;
            query = query.Where(n => n.UpdatedAt >= from);
        }

        if (criteria.UpdatedTo.HasValue)
        {
            DateTimeOffset to = criteria.UpdatedTo.Value;
            query = query.Where(n => n.UpdatedAt <= to);
        }

        if (!string.IsNullOrWhiteSpace(criteria.SearchQuery))
        {
            string trimmedSearch = criteria.SearchQuery.Trim();
            string pattern = $"%{EscapeLike(trimmedSearch)}%";
            HashSet<Guid> matches = ftsMatchIds ?? [];

            query = query.Where(n =>
                matches.Contains(n.Id) ||
                EF.Functions.Like(n.Title, pattern, "\\") ||
                EF.Functions.Like(n.PlainTextPreview, pattern, "\\") ||
                (n.Notebook != null && EF.Functions.Like(n.Notebook.Name, pattern, "\\")) ||
                n.NoteTags.Any(nt =>
                    nt.DeletedAt == null &&
                    nt.Tag != null &&
                    nt.Tag.DeletedAt == null &&
                    EF.Functions.Like(nt.Tag.Name, pattern, "\\")) ||
                n.Attachments.Any(a =>
                    a.DeletedAt == null &&
                    EF.Functions.Like(a.OriginalFileName, pattern, "\\")));
        }

        return criteria.Section == NoteSectionFilter.Recent
            ? query.OrderByDescending(n => n.UpdatedAt).Take(Math.Max(1, criteria.RecentLimit))
            : query.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.UpdatedAt);
    }

    public Task<Note?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _dbContext.Notes
            .Where(n => n.DeletedAt == null && n.Id == id)
            .Include(n => n.Notebook)
            .Include(n => n.NoteTags.Where(nt => nt.DeletedAt == null))
                .ThenInclude(nt => nt.Tag)
            .AsSplitQuery()
            .FirstOrDefaultAsync(ct);

    public async Task<NoteSectionCountsDto> GetSectionCountsAsync(CancellationToken ct = default)
    {
        var counts = await _dbContext.Notes
            .AsNoTracking()
            .Where(n => n.DeletedAt == null)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                AllCount = g.Count(n => !n.IsArchived),
                FavoritesCount = g.Count(n => n.IsFavorite && !n.IsArchived),
                ArchivedCount = g.Count(n => n.IsArchived)
            })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        int allCount = counts?.AllCount ?? 0;
        int favoritesCount = counts?.FavoritesCount ?? 0;
        int archivedCount = counts?.ArchivedCount ?? 0;
        int recentCount = Math.Min(allCount, 25);

        return new NoteSectionCountsDto(allCount, favoritesCount, recentCount, archivedCount);
    }

    public Task AddAsync(Note note, CancellationToken ct = default) =>
        _dbContext.Notes.AddAsync(note, ct).AsTask();

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        _dbContext.SaveChangesAsync(ct);

    private async Task<HashSet<Guid>> SearchFtsIdsAsync(string searchText, CancellationToken ct)
    {
        var ids = new HashSet<Guid>();
        if (!_dbContext.Database.IsSqlite())
        {
            return ids;
        }

        string? ftsQuery = BuildFtsPrefixQuery(searchText);
        if (string.IsNullOrEmpty(ftsQuery))
        {
            return ids;
        }

        DbConnection connection = _dbContext.Database.GetDbConnection();
        bool shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await using DbCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT NoteId FROM NotesFts WHERE NotesFts MATCH @query;";
            DbParameter param = cmd.CreateParameter();
            param.ParameterName = "@query";
            param.Value = ftsQuery;
            cmd.Parameters.Add(param);

            await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!reader.IsDBNull(0) && Guid.TryParse(reader.GetString(0), out Guid id))
                {
                    ids.Add(id);
                }
            }
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }

        return ids;
    }

    private static string? BuildFtsPrefixQuery(string searchText)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();

        foreach (char ch in searchText)
        {
            if (char.IsLetterOrDigit(ch))
            {
                current.Append(ch);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        if (tokens.Count == 0)
        {
            return null;
        }

        return string.Join(" AND ", tokens.Select(t => $"\"{t}\"*"));
    }

    private static string EscapeLike(string input) =>
        input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
