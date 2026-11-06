using Logistica.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Logistica.Infrastructure.Persistence.Configurations;

// S25 (§14.2.6 DESIGN.md): evidences live in PostgreSQL as bytea, inserted in the same
// SaveChanges as the constancia or incidencia that points to them. Rows are never modified,
// so the table only carries fecha_creacion (S23).
public sealed class EvidenciaConfig : IEntityTypeConfiguration<Evidencia>
{
    public void Configure(EntityTypeBuilder<Evidencia> builder)
    {
        builder.ToTable("evidencias");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(e => e.ParadaId).HasColumnName("parada_id").IsRequired();
        builder.Property(e => e.ContentType).HasColumnName("content_type").HasMaxLength(100).IsRequired();
        builder.Property(e => e.TamanoBytes).HasColumnName("tamano_bytes").IsRequired();
        builder.Property(e => e.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(e => e.Contenido).HasColumnName("contenido").HasColumnType("bytea").IsRequired();
        builder.Property<DateTimeOffset>("FechaCreacion").HasColumnName("fecha_creacion").HasDefaultValueSql("now()").IsRequired();
        builder.Ignore(e => e.Url);
        builder.HasIndex(e => e.ParadaId).HasDatabaseName("ix_evidencias_parada_id");
    }
}
