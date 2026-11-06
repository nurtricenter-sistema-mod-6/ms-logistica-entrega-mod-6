using Logistica.Application.PaquetesRecibidos;
using Logistica.Domain.Repartidores;
using Logistica.Domain.Rutas;
using Logistica.Infrastructure.Inbox;
using Logistica.Infrastructure.Outbox;
using Logistica.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Logistica.Infrastructure.Persistence;

public sealed class LogisticaDbContext(DbContextOptions<LogisticaDbContext> options, TimeProvider? reloj = null) : DbContext(options)
{
    // S23 (§14.2.5): every SaveChanges stamps the audit dates, whoever calls it (UnitOfWork,
    // PaqueteRecibidoStore, the inbox).
    private readonly TimeProvider _reloj = reloj ?? TimeProvider.System;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Auditoria.Aplicar(ChangeTracker, _reloj);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Auditoria.Aplicar(ChangeTracker, _reloj);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public DbSet<RutaEntrega> Rutas => Set<RutaEntrega>();
    public DbSet<Repartidor> Repartidores => Set<Repartidor>();
    public DbSet<PaqueteRecibido> PaquetesRecibidos => Set<PaqueteRecibido>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<EventoProcesado> EventosProcesados => Set<EventoProcesado>();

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
    }
}
