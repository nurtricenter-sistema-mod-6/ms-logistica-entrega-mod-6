using Logistica.Application.PaquetesRecibidos;
using Logistica.Domain.Repartidores;
using Logistica.Domain.Rutas;
using Logistica.Infrastructure.Inbox;
using Logistica.Infrastructure.Outbox;
using Logistica.Infrastructure.Persistence.Configurations;
using Logistica.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Logistica.Infrastructure.Persistence;

public sealed class LogisticaDbContext(DbContextOptions<LogisticaDbContext> options, TimeProvider? reloj = null) : DbContext(options)
{
    // S23 (§14.2.5): every SaveChanges stamps the audit dates, whoever calls it (UnitOfWork,
    // PaqueteRecibidoStore, the inbox).
    private readonly TimeProvider _reloj = reloj ?? TimeProvider.System;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RechazarCambiosEnEvidencias();
        Auditoria.Aplicar(ChangeTracker, _reloj);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RechazarCambiosEnEvidencias();
        Auditoria.Aplicar(ChangeTracker, _reloj);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // S25 (§14.2.6): an evidence is the proof behind a claim (RN-16), so a stored row is never
    // updated or deleted. Reaching this is a programming error, not a client input.
    private void RechazarCambiosEnEvidencias()
    {
        if (ChangeTracker.Entries<Evidencia>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Las evidencias son inmutables: no se modifican ni se eliminan.");
    }

    public DbSet<RutaEntrega> Rutas => Set<RutaEntrega>();
    public DbSet<Repartidor> Repartidores => Set<Repartidor>();
    public DbSet<PaqueteRecibido> PaquetesRecibidos => Set<PaqueteRecibido>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<EventoProcesado> EventosProcesados => Set<EventoProcesado>();
    public DbSet<Evidencia> Evidencias => Set<Evidencia>();

    // Sin DbSet<ParadaEntrega> publico: se accede unicamente por navegacion desde RutaEntrega,
    // coherente con que no existe (ni debe existir) un repositorio de paradas (§14.4 DESIGN.md).

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new RutaEntregaConfig());
        modelBuilder.ApplyConfiguration(new ParadaEntregaConfig());
        modelBuilder.ApplyConfiguration(new RepartidorConfig());
        modelBuilder.ApplyConfiguration(new PaqueteRecibidoConfig());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfig());
        modelBuilder.ApplyConfiguration(new EventoProcesadoConfig());
        modelBuilder.ApplyConfiguration(new EvidenciaConfig());
    }
}
