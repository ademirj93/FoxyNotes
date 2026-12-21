using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FoxyNotes.Infrastructure.Persistence.Configurations;

internal sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> builder)
    {
        builder.ToTable("Notes");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).HasMaxLength(300).IsRequired();
        builder.Property(x => x.ContentJson).IsRequired();
        builder.Property(x => x.PlainTextPreview).HasMaxLength(250).IsRequired();
        builder.Property(x => x.IconKey).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(128).IsRequired();

        builder.HasOne(x => x.Notebook)
            .WithMany(nb => nb.Notes)
            .HasForeignKey(x => x.NotebookId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.NotebookId, x.IsArchived, x.UpdatedAt });
        builder.HasIndex(x => new { x.IsFavorite, x.IsArchived });
        builder.HasIndex(x => x.UpdatedAt);
        builder.HasIndex(x => x.DeletedAt);
    }
}
