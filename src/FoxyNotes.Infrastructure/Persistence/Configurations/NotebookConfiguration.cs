using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FoxyNotes.Infrastructure.Persistence.Configurations;

internal sealed class NotebookConfiguration : IEntityTypeConfiguration<Notebook>
{
    public void Configure(EntityTypeBuilder<Notebook> builder)
    {
        builder.ToTable("Notebooks");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).HasMaxLength(120).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.IconKey).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ColorHex).HasMaxLength(7).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(128).IsRequired();

        builder.HasIndex(x => x.UpdatedAt);
        builder.HasIndex(x => x.DeletedAt);
    }
}
