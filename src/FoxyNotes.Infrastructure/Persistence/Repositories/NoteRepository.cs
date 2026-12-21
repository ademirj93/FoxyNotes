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
        IQueryable<Note> query = _dbContext.Notes
            .AsNoTracking()
            .Where(n => n.DeletedAt == null)
            .Include(n => n.Notebook)
            .Include(n => n.NoteTags.Where(nt => nt.DeletedAt == null))
                .ThenInclude(nt => nt.Tag);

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
            HashSet<Guid> ftsMatchIds = await SearchFtsIdsAsync(trimmedSearch, ct).ConfigureAwait(false);
            string pattern = $"%{EscapeLike(trimmedSearch)}%";

            query = query.Where(n =>
                ftsMatchIds.Contains(n.Id) ||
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

        query = criteria.Section == NoteSectionFilter.Recent
            ? query.OrderByDescending(n => n.UpdatedAt).Take(Math.Max(1, criteria.RecentLimit))
            : query.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.UpdatedAt);

        return await query.ToListAsync(ct).ConfigureAwait(false);
    }

    public Task<Note?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _dbContext.Notes
            .Where(n => n.DeletedAt == null && n.Id == id)
            .Include(n => n.Notebook)
            .Include(n => n.NoteTags.Where(nt => nt.DeletedAt == null))
                .ThenInclude(nt => nt.Tag)
            .FirstOrDefaultAsync(ct);

    public async Task<NoteSectionCountsDto> GetSectionCountsAsync(CancellationToken ct = default)
    {
        IQueryable<Note> activeNotes = _dbContext.Notes.AsNoTracking().Where(n => n.DeletedAt == null);

        int allCount = await activeNotes.CountAsync(n => !n.IsArchived, ct).ConfigureAwait(false);
        int favoritesCount = await activeNotes.CountAsync(n => n.IsFavorite && !n.IsArchived, ct).ConfigureAwait(false);
        int archivedCount = await activeNotes.CountAsync(n => n.IsArchived, ct).ConfigureAwait(false);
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
