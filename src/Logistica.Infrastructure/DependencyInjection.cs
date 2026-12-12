using Logistica.Application.Abstractions;
using Logistica.Application.PaquetesRecibidos;
using Logistica.Application.Rutas.RetirarEntregasCanceladas;
using Logistica.Domain.Repartidores;
using Logistica.Domain.Rutas;
using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Outbox;
using Logistica.Infrastructure.Persistence;
using Logistica.Infrastructure.Persistence.Repositories;
using Logistica.Infrastructure.Storage;
using Joseco.DDD.Core.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logistica.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddLogisticaInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System); // D7: injectable clock
        services.AddDbContext<LogisticaDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Postgres")));

        services.AddScoped<IRutaEntregaRepository, RutaEntregaRepository>();
        services.AddScoped<IRepartidorRepository, RepartidorRepository>();
        services.AddScoped<IPaqueteRecibidoStore, PaqueteRecibidoStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IEvidenciaStorage, PostgresEvidenciaStorage>(); // same commit as the aggregate

        // DESIGN.md §21: RabbitMQ (exchange topic nurtricenter.events) con Transactional Outbox
        // para publicar y un consumidor con inbox idempotente. No hay HTTP entre microservicios (A4).
        services.Configure<RabbitMqOptions>(configuration.GetSection("RabbitMq"));
        services.AddSingleton<RabbitMqConexion>();
        services.AddSingleton<RabbitMqPublicador>();
        services.AddSingleton<IPublicadorOutbox>(sp => sp.GetRequiredService<RabbitMqPublicador>());
        services.AddScoped<ProcesadorOutbox>();
        services.AddScoped<IIntegrationEventPublisher, OutboxIntegrationEventPublisher>();
        services.AddHostedService<OutboxPublisherBackgroundService>();
        services.AddScoped<IManejadorEventoIntegracion, PaquetesListosManejador>();
        services.AddScoped<IManejadorEventoIntegracion, ContratoCanceladoManejador>();
        services.AddScoped<IManejadorEventoIntegracion, CalendarioCanceladoManejador>();
        services.AddSingleton<ProcesadorMensajeIntegracion>();
        services.AddHostedService<ConsumidorEventosIntegracion>();

        return services;
    }
}
