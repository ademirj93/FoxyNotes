using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FoxyNotes.Infrastructure.Persistence.Configurations;

internal sealed class TagAndRelationConfiguration :
    IEntityTypeConfiguration<Tag>,
    IEntityTypeConfiguration<NoteTag>,
    IEntityTypeConfiguration<Attachment>,
    IEntityTypeConfiguration<AppPreference>,
    IEntityTypeConfiguration<SyncOperationRecord>,
    IEntityTypeConfiguration<SyncConflictRecord>
{
    public void Configure(EntityTypeBuilder<Tag> builder)
    {
        builder.ToTable("Tags");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).HasMaxLength(60).IsRequired();
        builder.Property(x => x.NormalizedName).HasMaxLength(60).IsRequired();
        builder.Property(x => x.ColorHex).HasMaxLength(7).IsRequired();
        builder.Property(x => x.IconKey).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(128).IsRequired();

        builder.HasIndex(x => x.NormalizedName)
            .IsUnique()
            .HasFilter("DeletedAt IS NULL");
    }

    public void Configure(EntityTypeBuilder<NoteTag> builder)
    {
        builder.ToTable("NoteTags");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ContentHash).HasMaxLength(128).IsRequired();

        builder.HasOne(x => x.Note)
            .WithMany(n => n.NoteTags)
            .HasForeignKey(x => x.NoteId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Tag)
            .WithMany(t => t.NoteTags)
            .HasForeignKey(x => x.TagId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.NoteId, x.TagId })
            .IsUnique()
            .HasFilter("DeletedAt IS NULL");
    }

    public void Configure(EntityTypeBuilder<Attachment> builder)
    {
        builder.ToTable("Attachments");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.OriginalFileName).HasMaxLength(255).IsRequired();
        builder.Property(x => x.StoredFileName).HasMaxLength(255).IsRequired();
        builder.Property(x => x.ContentType).HasMaxLength(120).IsRequired();
        builder.Property(x => x.Sha256Hash).HasMaxLength(128).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(128).IsRequired();

        builder.HasOne(x => x.Note)
            .WithMany(n => n.Attachments)
            .HasForeignKey(x => x.NoteId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.NoteId);
        builder.HasIndex(x => x.DeletedAt);
    }

    public void Configure(EntityTypeBuilder<AppPreference> builder)
    {
        builder.ToTable("AppPreferences");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(120).IsRequired();
        builder.Property(x => x.Value).IsRequired();
    }

    public void Configure(EntityTypeBuilder<SyncOperationRecord> builder)
    {
        builder.ToTable("SyncOperations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProviderName).HasMaxLength(60).IsRequired();
        builder.Property(x => x.OperationType).HasMaxLength(80).IsRequired();
        builder.Property(x => x.Summary).HasMaxLength(500).IsRequired();
        builder.HasIndex(x => x.StartedAt);
    }

    public void Configure(EntityTypeBuilder<SyncConflictRecord> builder)
    {
        builder.ToTable("SyncConflicts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EntityType).HasMaxLength(60).IsRequired();
        builder.HasIndex(x => new { x.EntityId, x.ResolvedAt });
    }
}
