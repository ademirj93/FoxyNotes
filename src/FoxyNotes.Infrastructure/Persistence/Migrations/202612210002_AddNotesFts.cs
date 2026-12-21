using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FoxyNotes.Infrastructure.Persistence.Migrations;

[DbContext(typeof(FoxyNotesDbContext))]
[Migration("202612210002_AddNotesFts")]
public partial class AddNotesFts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE VIRTUAL TABLE IF NOT EXISTS NotesFts USING fts5(
                NoteId UNINDEXED,
                Title,
                BodyText,
                tokenize = 'unicode61 remove_diacritics 2'
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE IF EXISTS NotesFts;");
    }

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        FoxyNotesDbContextModelSnapshot.BuildSnapshotModel(modelBuilder);
    }
}
