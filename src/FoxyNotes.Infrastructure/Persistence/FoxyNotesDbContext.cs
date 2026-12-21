using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FoxyNotes.Infrastructure.Persistence;

public sealed class FoxyNotesDbContext : DbContext
{
    public FoxyNotesDbContext(DbContextOptions<FoxyNotesDbContext> options) : base(options)
    {
    }

    public DbSet<Notebook> Notebooks => Set<Notebook>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<NoteTag> NoteTags => Set<NoteTag>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<AppPreference> AppPreferences => Set<AppPreference>();
    public DbSet<SyncOperationRecord> SyncOperations => Set<SyncOperationRecord>();
    public DbSet<SyncConflictRecord> SyncConflicts => Set<SyncConflictRecord>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        List<PendingFtsEntry> pendingFts = CapturePendingFtsEntries();
        int affected = await base.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (pendingFts.Count > 0 && Database.IsSqlite())
        {
            await ApplyFtsUpdatesAsync(pendingFts, cancellationToken).ConfigureAwait(false);
        }

        return affected;
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<DateTimeOffsetUtcTicksConverter>();

        configurationBuilder.Properties<DateTimeOffset?>()
            .HaveConversion<NullableDateTimeOffsetUtcTicksConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FoxyNotesDbContext).Assembly);
    }

    private List<PendingFtsEntry> CapturePendingFtsEntries()
    {
        var entries = new List<PendingFtsEntry>();
        foreach (EntityEntry<Note> entry in ChangeTracker.Entries<Note>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                Note note = entry.Entity;
                bool isActive = entry.State != EntityState.Deleted && !note.IsDeleted;
                entries.Add(new PendingFtsEntry(
                    note.Id.ToString().ToUpperInvariant(),
                    note.Title,
                    isActive ? note.GetPlainText() : string.Empty,
                    isActive));
            }
        }

        return entries;
    }

    private async Task ApplyFtsUpdatesAsync(List<PendingFtsEntry> entries, CancellationToken ct)
    {
        foreach (PendingFtsEntry entry in entries)
        {
            await Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM NotesFts WHERE NoteId = {entry.NoteIdText};",
                ct).ConfigureAwait(false);

            if (entry.IsActive)
            {
                await Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO NotesFts (NoteId, Title, BodyText) VALUES ({entry.NoteIdText}, {entry.Title}, {entry.BodyText});",
                    ct).ConfigureAwait(false);
            }
        }
    }

    private sealed record PendingFtsEntry(string NoteIdText, string Title, string BodyText, bool IsActive);

    private sealed class DateTimeOffsetUtcTicksConverter : ValueConverter<DateTimeOffset, long>
    {
        public DateTimeOffsetUtcTicksConverter()
            : base(
                v => v.UtcTicks,
                v => new DateTimeOffset(v, TimeSpan.Zero))
        {
        }
    }

    private sealed class NullableDateTimeOffsetUtcTicksConverter : ValueConverter<DateTimeOffset?, long?>
    {
        public NullableDateTimeOffsetUtcTicksConverter()
            : base(
                v => v.HasValue ? v.Value.UtcTicks : null,
                v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null)
        {
        }
    }
}
