using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace FoxyNotes.Infrastructure.Persistence.Migrations;

[DbContext(typeof(FoxyNotesDbContext))]
partial class FoxyNotesDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        BuildSnapshotModel(modelBuilder);
    }

    internal static void BuildSnapshotModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.16");

        modelBuilder.Entity("FoxyNotes.Domain.Entities.AppPreference", b =>
        {
            b.Property<string>("Key")
                .HasMaxLength(120)
                .HasColumnType("TEXT");

            b.Property<long>("UpdatedAt")
                .HasColumnType("INTEGER");

            b.Property<string>("Value")
                .IsRequired()
                .HasColumnType("TEXT");

            b.HasKey("Key");

            b.ToTable("AppPreferences", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Attachment", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<string>("ContentHash")
                .IsRequired()
                .HasMaxLength(128)
                .HasColumnType("TEXT");

            b.Property<string>("ContentType")
                .IsRequired()
                .HasMaxLength(120)
                .HasColumnType("TEXT");

            b.Property<long>("CreatedAt")
                .HasColumnType("INTEGER");

            b.Property<long?>("DeletedAt")
                .HasColumnType("INTEGER");

            b.Property<int>("Kind")
                .HasColumnType("INTEGER");

            b.Property<long>("LastSyncedVersion")
                .HasColumnType("INTEGER");

            b.Property<Guid>("NoteId")
                .HasColumnType("TEXT");

            b.Property<string>("OriginalFileName")
                .IsRequired()
                .HasMaxLength(255)
                .HasColumnType("TEXT");

            b.Property<string>("Sha256Hash")
                .IsRequired()
                .HasMaxLength(128)
                .HasColumnType("TEXT");

            b.Property<long>("SizeBytes")
                .HasColumnType("INTEGER");

            b.Property<string>("StoredFileName")
                .IsRequired()
                .HasMaxLength(255)
                .HasColumnType("TEXT");

            b.Property<int>("SyncStatus")
                .HasColumnType("INTEGER");

            b.Property<long>("UpdatedAt")
                .HasColumnType("INTEGER");

            b.Property<long>("Version")
                .HasColumnType("INTEGER");

            b.HasKey("Id");

            b.HasIndex("DeletedAt");

            b.HasIndex("NoteId");

            b.ToTable("Attachments", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Note", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<string>("ContentHash")
                .IsRequired()
                .HasMaxLength(128)
                .HasColumnType("TEXT");

            b.Property<string>("ContentJson")
                .IsRequired()
                .HasColumnType("TEXT");

            b.Property<long>("CreatedAt")
                .HasColumnType("INTEGER");

            b.Property<long?>("DeletedAt")
                .HasColumnType("INTEGER");

            b.Property<string>("IconKey")
                .IsRequired()
                .HasMaxLength(100)
                .HasColumnType("TEXT");

            b.Property<int>("IconType")
                .HasColumnType("INTEGER");

            b.Property<bool>("IsArchived")
                .HasColumnType("INTEGER");

            b.Property<bool>("IsFavorite")
                .HasColumnType("INTEGER");

            b.Property<bool>("IsPinned")
                .HasColumnType("INTEGER");

            b.Property<long>("LastSyncedVersion")
                .HasColumnType("INTEGER");

            b.Property<Guid>("NotebookId")
                .HasColumnType("TEXT");

            b.Property<string>("PlainTextPreview")
                .IsRequired()
                .HasMaxLength(250)
                .HasColumnType("TEXT");

            b.Property<int>("SyncStatus")
                .HasColumnType("INTEGER");

            b.Property<string>("Title")
                .IsRequired()
                .HasMaxLength(300)
                .HasColumnType("TEXT");

            b.Property<long>("UpdatedAt")
                .HasColumnType("INTEGER");

            b.Property<long>("Version")
                .HasColumnType("INTEGER");

            b.HasKey("Id");

            b.HasIndex("DeletedAt");

            b.HasIndex("UpdatedAt");

            b.HasIndex("IsFavorite", "IsArchived");

            b.HasIndex("NotebookId", "IsArchived", "UpdatedAt");

            b.ToTable("Notes", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.NoteTag", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<string>("ContentHash")
                .IsRequired()
                .HasMaxLength(128)
                .HasColumnType("TEXT");

            b.Property<long>("CreatedAt")
                .HasColumnType("INTEGER");

            b.Property<long?>("DeletedAt")
                .HasColumnType("INTEGER");

            b.Property<long>("LastSyncedVersion")
                .HasColumnType("INTEGER");

            b.Property<Guid>("NoteId")
                .HasColumnType("TEXT");

            b.Property<int>("SyncStatus")
                .HasColumnType("INTEGER");

            b.Property<Guid>("TagId")
                .HasColumnType("TEXT");

            b.Property<long>("UpdatedAt")
                .HasColumnType("INTEGER");

            b.Property<long>("Version")
                .HasColumnType("INTEGER");

            b.HasKey("Id");

            b.HasIndex("TagId");

            b.HasIndex("NoteId", "TagId")
                .IsUnique()
                .HasFilter("DeletedAt IS NULL");

            b.ToTable("NoteTags", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Notebook", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<string>("ColorHex")
                .IsRequired()
                .HasMaxLength(7)
                .HasColumnType("TEXT");

            b.Property<string>("ContentHash")
                .IsRequired()
                .HasMaxLength(128)
                .HasColumnType("TEXT");

            b.Property<long>("CreatedAt")
                .HasColumnType("INTEGER");

            b.Property<long?>("DeletedAt")
                .HasColumnType("INTEGER");

            b.Property<string>("Description")
                .HasMaxLength(500)
                .HasColumnType("TEXT");

            b.Property<string>("IconKey")
                .IsRequired()
                .HasMaxLength(100)
                .HasColumnType("TEXT");

            b.Property<int>("IconType")
                .HasColumnType("INTEGER");

            b.Property<bool>("IsArchived")
                .HasColumnType("INTEGER");

            b.Property<bool>("IsDefault")
                .HasColumnType("INTEGER");

            b.Property<long>("LastSyncedVersion")
                .HasColumnType("INTEGER");

            b.Property<string>("Name")
                .IsRequired()
                .HasMaxLength(120)
                .HasColumnType("TEXT");

            b.Property<int>("SyncStatus")
                .HasColumnType("INTEGER");

            b.Property<long>("UpdatedAt")
                .HasColumnType("INTEGER");

            b.Property<long>("Version")
                .HasColumnType("INTEGER");

            b.HasKey("Id");

            b.HasIndex("DeletedAt");

            b.HasIndex("UpdatedAt");

            b.ToTable("Notebooks", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.SyncConflictRecord", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<long>("DetectedAt")
                .HasColumnType("INTEGER");

            b.Property<Guid>("EntityId")
                .HasColumnType("TEXT");

            b.Property<string>("EntityType")
                .IsRequired()
                .HasMaxLength(60)
                .HasColumnType("TEXT");

            b.Property<string>("LocalPayloadJson")
                .IsRequired()
                .HasColumnType("TEXT");

            b.Property<long>("LocalVersion")
                .HasColumnType("INTEGER");

            b.Property<string>("RemoteDeviceId")
                .HasColumnType("TEXT");

            b.Property<string>("RemotePayloadJson")
                .IsRequired()
                .HasColumnType("TEXT");

            b.Property<long>("RemoteVersion")
                .HasColumnType("INTEGER");

            b.Property<long?>("ResolvedAt")
                .HasColumnType("INTEGER");

            b.HasKey("Id");

            b.HasIndex("EntityId", "ResolvedAt");

            b.ToTable("SyncConflicts", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.SyncOperationRecord", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<long?>("CompletedAt")
                .HasColumnType("INTEGER");

            b.Property<string>("ErrorMessage")
                .HasColumnType("TEXT");

            b.Property<string>("OperationType")
                .IsRequired()
                .HasMaxLength(80)
                .HasColumnType("TEXT");

            b.Property<string>("ProviderName")
                .IsRequired()
                .HasMaxLength(60)
                .HasColumnType("TEXT");

            b.Property<int>("Result")
                .HasColumnType("INTEGER");

            b.Property<long>("StartedAt")
                .HasColumnType("INTEGER");

            b.Property<string>("Summary")
                .IsRequired()
                .HasMaxLength(500)
                .HasColumnType("TEXT");

            b.HasKey("Id");

            b.HasIndex("StartedAt");

            b.ToTable("SyncOperations", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Tag", b =>
        {
            b.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("TEXT");

            b.Property<string>("ColorHex")
                .IsRequired()
                .HasMaxLength(7)
                .HasColumnType("TEXT");

            b.Property<string>("ContentHash")
                .IsRequired()
                .HasMaxLength(128)
                .HasColumnType("TEXT");

            b.Property<long>("CreatedAt")
                .HasColumnType("INTEGER");

            b.Property<long?>("DeletedAt")
                .HasColumnType("INTEGER");

            b.Property<string>("IconKey")
                .IsRequired()
                .HasMaxLength(100)
                .HasColumnType("TEXT");

            b.Property<int>("IconType")
                .HasColumnType("INTEGER");

            b.Property<long>("LastSyncedVersion")
                .HasColumnType("INTEGER");

            b.Property<string>("Name")
                .IsRequired()
                .HasMaxLength(60)
                .HasColumnType("TEXT");

            b.Property<string>("NormalizedName")
                .IsRequired()
                .HasMaxLength(60)
                .HasColumnType("TEXT");

            b.Property<int>("SyncStatus")
                .HasColumnType("INTEGER");

            b.Property<long>("UpdatedAt")
                .HasColumnType("INTEGER");

            b.Property<long>("Version")
                .HasColumnType("INTEGER");

            b.HasKey("Id");

            b.HasIndex("NormalizedName")
                .IsUnique()
                .HasFilter("DeletedAt IS NULL");

            b.ToTable("Tags", (string?)null);
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Attachment", b =>
        {
            b.HasOne("FoxyNotes.Domain.Entities.Note", "Note")
                .WithMany("Attachments")
                .HasForeignKey("NoteId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.Navigation("Note");
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Note", b =>
        {
            b.HasOne("FoxyNotes.Domain.Entities.Notebook", "Notebook")
                .WithMany("Notes")
                .HasForeignKey("NotebookId")
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired();

            b.Navigation("Notebook");
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.NoteTag", b =>
        {
            b.HasOne("FoxyNotes.Domain.Entities.Note", "Note")
                .WithMany("NoteTags")
                .HasForeignKey("NoteId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.HasOne("FoxyNotes.Domain.Entities.Tag", "Tag")
                .WithMany("NoteTags")
                .HasForeignKey("TagId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.Navigation("Note");

            b.Navigation("Tag");
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Note", b =>
        {
            b.Navigation("Attachments");

            b.Navigation("NoteTags");
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Notebook", b =>
        {
            b.Navigation("Notes");
        });

        modelBuilder.Entity("FoxyNotes.Domain.Entities.Tag", b =>
        {
            b.Navigation("NoteTags");
        });
    }
}
