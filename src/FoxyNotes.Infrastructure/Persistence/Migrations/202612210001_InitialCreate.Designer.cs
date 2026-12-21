using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FoxyNotes.Infrastructure.Persistence.Migrations;

[DbContext(typeof(FoxyNotesDbContext))]
[Migration("202612210001_InitialCreate")]
partial class InitialCreate
{
    /// <inheritdoc />
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        FoxyNotesDbContextModelSnapshot.BuildSnapshotModel(modelBuilder);
    }
}
