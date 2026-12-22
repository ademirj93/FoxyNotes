using System.Data.Common;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Infrastructure.Persistence;

internal sealed class SqliteAppInitializer : IAppInitializer
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly LocalStoragePathProvider _storagePaths;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<SqliteAppInitializer> _logger;

    public SqliteAppInitializer(
        IServiceScopeFactory scopeFactory,
        LocalStoragePathProvider storagePaths,
        IDateTimeProvider clock,
        ILogger<SqliteAppInitializer> logger)
    {
        _scopeFactory = scopeFactory;
        _storagePaths = storagePaths;
        _clock = clock;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _storagePaths.EnsureDirectoriesCreated();

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        FoxyNotesDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();

        bool isNewDatabase = !File.Exists(_storagePaths.DatabaseFilePath) || new FileInfo(_storagePaths.DatabaseFilePath).Length == 0;
        if (isNewDatabase)
        {
            await dbContext.Database.ExecuteSqlRawAsync("PRAGMA auto_vacuum = INCREMENTAL;", ct).ConfigureAwait(false);
        }

        await dbContext.Database.MigrateAsync(ct).ConfigureAwait(false);
        await ConfigureSqlitePragmasAsync(dbContext, ct).ConfigureAwait(false);
        await VerifyIntegrityAsync(dbContext, ct).ConfigureAwait(false);
        await BackfillFtsIndexIfNeededAsync(dbContext, ct).ConfigureAwait(false);
        await EnsureDefaultNotebookAsync(dbContext, ct).ConfigureAwait(false);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA shrink_memory;", ct).ConfigureAwait(false);
    }

    private static async Task BackfillFtsIndexIfNeededAsync(FoxyNotesDbContext dbContext, CancellationToken ct)
    {
        int activeCount = await dbContext.Notes
            .AsNoTracking()
            .CountAsync(n => n.DeletedAt == null, ct)
            .ConfigureAwait(false);

        if (activeCount == 0)
        {
            return;
        }

        DbConnection connection = dbContext.Database.GetDbConnection();
        bool shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await using DbCommand countCmd = connection.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM NotesFts;";
            long ftsCount = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            if (ftsCount >= activeCount)
            {
                return;
            }

            List<Note> activeNotes = await dbContext.Notes
                .AsNoTracking()
                .Where(n => n.DeletedAt == null)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            await dbContext.Database.ExecuteSqlRawAsync("DELETE FROM NotesFts;", ct).ConfigureAwait(false);
            foreach (Note note in activeNotes)
            {
                string idText = note.Id.ToString().ToUpperInvariant();
                string body = note.GetPlainText();
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO NotesFts (NoteId, Title, BodyText) VALUES ({idText}, {note.Title}, {body});",
                    ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task ConfigureSqlitePragmasAsync(FoxyNotesDbContext dbContext, CancellationToken ct)
    {
        const string pragmas = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA temp_store = MEMORY;
            PRAGMA cache_size = -1024;
            PRAGMA busy_timeout = 5000;
            PRAGMA incremental_vacuum(64);
            """;
        await dbContext.Database.ExecuteSqlRawAsync(pragmas, ct).ConfigureAwait(false);
    }

    private async Task VerifyIntegrityAsync(FoxyNotesDbContext dbContext, CancellationToken ct)
    {
        DbConnection connection = dbContext.Database.GetDbConnection();
        bool shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            object? result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            string status = result?.ToString() ?? "unknown";

            if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError("SQLite integrity check returned unexpected status: {Status}", status);
                throw new InvalidOperationException($"SQLite database integrity check failed: {status}");
            }

            _logger.LogInformation("SQLite initialized and integrity check passed at {DatabasePath}", _storagePaths.DatabaseFilePath);
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task EnsureDefaultNotebookAsync(FoxyNotesDbContext dbContext, CancellationToken ct)
    {
        bool hasAnyActiveNotebook = await dbContext.Notebooks
            .AnyAsync(nb => nb.DeletedAt == null, ct)
            .ConfigureAwait(false);

        if (hasAnyActiveNotebook)
        {
            return;
        }

        var defaultNotebook = Notebook.Create(
            name: "Geral",
            now: _clock.UtcNow,
            description: "Caderno padrão para anotações rápidas",
            iconKey: "📓",
            iconType: IconType.Emoji,
            colorHex: "#6366F1",
            isDefault: true);

        await dbContext.Notebooks.AddAsync(defaultNotebook, ct).ConfigureAwait(false);
        await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Seeded default notebook {NotebookId}", defaultNotebook.Id);
    }
}
