using FoxyNotes.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FoxyNotes.Infrastructure.Persistence;

public sealed class FoxyNotesDesignTimeDbContextFactory : IDesignTimeDbContextFactory<FoxyNotesDbContext>
{
    public FoxyNotesDbContext CreateDbContext(string[] args)
    {
        var pathProvider = new LocalStoragePathProvider();
        var optionsBuilder = new DbContextOptionsBuilder<FoxyNotesDbContext>();
        optionsBuilder.UseSqlite($"Data Source={pathProvider.DatabaseFilePath}");
        return new FoxyNotesDbContext(optionsBuilder.Options);
    }
}
