using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Logistica.Infrastructure.Persistence;

// S23 (§14.2.5 DESIGN.md): creation and modification dates of every creatable or modifiable
// table. Postgres stores the instant in UTC (timestamptz); reads present it in Bolivia time.
internal static class Auditoria
{
    private const string Creacion = "FechaCreacion";
    private const string Modificacion = "FechaModificacion";

    public static void Configurar<T>(EntityTypeBuilder<T> builder) where T : class
    {
        // The default backfills existing rows when the migration adds the columns.
        builder.Property<DateTimeOffset>(Creacion).HasColumnName("fecha_creacion").HasDefaultValueSql("now()").IsRequired();
        builder.Property<DateTimeOffset>(Modificacion).HasColumnName("fecha_modificacion").HasDefaultValueSql("now()").IsRequired();
    }

    public static void Aplicar(ChangeTracker changeTracker, TimeProvider reloj)
    {
        var ahora = reloj.GetUtcNow();

        foreach (var entrada in changeTracker.Entries())
        {
            if (entrada.Metadata.FindProperty(Creacion) is null)
                continue;

            // Create-only tables (evidencias, S25) carry fecha_creacion without fecha_modificacion.
            var tieneModificacion = entrada.Metadata.FindProperty(Modificacion) is not null;

            switch (entrada.State)
            {
                case EntityState.Added:
                    entrada.Property(Creacion).CurrentValue = ahora;
                    if (tieneModificacion)
                        entrada.Property(Modificacion).CurrentValue = ahora;
                    break;
                case EntityState.Modified:
                    entrada.Property(Creacion).IsModified = false; // never rewritten
                    if (tieneModificacion)
                        entrada.Property(Modificacion).CurrentValue = ahora;
                    break;
            }
        }
    }
}
