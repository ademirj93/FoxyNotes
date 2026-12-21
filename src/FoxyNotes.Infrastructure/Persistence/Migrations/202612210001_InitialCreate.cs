using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FoxyNotes.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AppPreferences",
            columns: table => new
            {
                Key = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                Value = table.Column<string>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AppPreferences", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "Notebooks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                IconKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                IconType = table.Column<int>(type: "INTEGER", nullable: false),
                ColorHex = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                IsArchived = table.Column<bool>(type: "INTEGER", nullable: false),
                IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                DeletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                Version = table.Column<long>(type: "INTEGER", nullable: false),
                LastSyncedVersion = table.Column<long>(type: "INTEGER", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                SyncStatus = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Notebooks", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SyncConflicts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                EntityType = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                EntityId = table.Column<Guid>(type: "TEXT", nullable: false),
                LocalPayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                RemotePayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                LocalVersion = table.Column<long>(type: "INTEGER", nullable: false),
                RemoteVersion = table.Column<long>(type: "INTEGER", nullable: false),
                RemoteDeviceId = table.Column<string>(type: "TEXT", nullable: true),
                DetectedAt = table.Column<long>(type: "INTEGER", nullable: false),
                ResolvedAt = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SyncConflicts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SyncOperations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ProviderName = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                OperationType = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Summary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                Result = table.Column<int>(type: "INTEGER", nullable: false),
                ErrorMessage = table.Column<string>(type: "TEXT", nullable: true),
                StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                CompletedAt = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SyncOperations", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Tags",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                ColorHex = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                IconKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                IconType = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                DeletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                Version = table.Column<long>(type: "INTEGER", nullable: false),
                LastSyncedVersion = table.Column<long>(type: "INTEGER", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                SyncStatus = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tags", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Notes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                NotebookId = table.Column<Guid>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                ContentJson = table.Column<string>(type: "TEXT", nullable: false),
                PlainTextPreview = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                IconKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                IconType = table.Column<int>(type: "INTEGER", nullable: false),
                IsFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                IsArchived = table.Column<bool>(type: "INTEGER", nullable: false),
                IsPinned = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                DeletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                Version = table.Column<long>(type: "INTEGER", nullable: false),
                LastSyncedVersion = table.Column<long>(type: "INTEGER", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                SyncStatus = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Notes", x => x.Id);
                table.ForeignKey(
                    name: "FK_Notes_Notebooks_NotebookId",
                    column: x => x.NotebookId,
                    principalTable: "Notebooks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Attachments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                NoteId = table.Column<Guid>(type: "TEXT", nullable: false),
                OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                StoredFileName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                ContentType = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                Sha256Hash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                DeletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                Version = table.Column<long>(type: "INTEGER", nullable: false),
                LastSyncedVersion = table.Column<long>(type: "INTEGER", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                SyncStatus = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Attachments", x => x.Id);
                table.ForeignKey(
                    name: "FK_Attachments_Notes_NoteId",
                    column: x => x.NoteId,
                    principalTable: "Notes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "NoteTags",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                NoteId = table.Column<Guid>(type: "TEXT", nullable: false),
                TagId = table.Column<Guid>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                DeletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                Version = table.Column<long>(type: "INTEGER", nullable: false),
                LastSyncedVersion = table.Column<long>(type: "INTEGER", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                SyncStatus = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NoteTags", x => x.Id);
                table.ForeignKey(
                    name: "FK_NoteTags_Notes_NoteId",
                    column: x => x.NoteId,
                    principalTable: "Notes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_NoteTags_Tags_TagId",
                    column: x => x.TagId,
                    principalTable: "Tags",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Attachments_DeletedAt",
            table: "Attachments",
            column: "DeletedAt");

        migrationBuilder.CreateIndex(
            name: "IX_Attachments_NoteId",
            table: "Attachments",
            column: "NoteId");

        migrationBuilder.CreateIndex(
            name: "IX_Notebooks_DeletedAt",
            table: "Notebooks",
            column: "DeletedAt");

        migrationBuilder.CreateIndex(
            name: "IX_Notebooks_UpdatedAt",
            table: "Notebooks",
            column: "UpdatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_Notes_DeletedAt",
            table: "Notes",
            column: "DeletedAt");

        migrationBuilder.CreateIndex(
            name: "IX_Notes_IsFavorite_IsArchived",
            table: "Notes",
            columns: new[] { "IsFavorite", "IsArchived" });

        migrationBuilder.CreateIndex(
            name: "IX_Notes_NotebookId_IsArchived_UpdatedAt",
            table: "Notes",
            columns: new[] { "NotebookId", "IsArchived", "UpdatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Notes_UpdatedAt",
            table: "Notes",
            column: "UpdatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_NoteTags_NoteId_TagId",
            table: "NoteTags",
            columns: new[] { "NoteId", "TagId" },
            unique: true,
            filter: "DeletedAt IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_NoteTags_TagId",
            table: "NoteTags",
            column: "TagId");

        migrationBuilder.CreateIndex(
            name: "IX_SyncConflicts_EntityId_ResolvedAt",
            table: "SyncConflicts",
            columns: new[] { "EntityId", "ResolvedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_SyncOperations_StartedAt",
            table: "SyncOperations",
            column: "StartedAt");

        migrationBuilder.CreateIndex(
            name: "IX_Tags_NormalizedName",
            table: "Tags",
            column: "NormalizedName",
            unique: true,
            filter: "DeletedAt IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AppPreferences");
        migrationBuilder.DropTable(name: "Attachments");
        migrationBuilder.DropTable(name: "NoteTags");
        migrationBuilder.DropTable(name: "SyncConflicts");
        migrationBuilder.DropTable(name: "SyncOperations");
        migrationBuilder.DropTable(name: "Notes");
        migrationBuilder.DropTable(name: "Tags");
        migrationBuilder.DropTable(name: "Notebooks");
    }
}
