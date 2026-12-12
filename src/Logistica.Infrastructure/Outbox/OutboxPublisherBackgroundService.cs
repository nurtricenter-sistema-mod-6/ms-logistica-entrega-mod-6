using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Persistence;

namespace Logistica.Infrastructure.Outbox;

/// <summary>
/// Segunda mitad del patrón Transactional Outbox: cada pocos segundos ejecuta un ciclo de
/// ProcesadorOutbox, que publica las filas pendientes en RabbitMQ con publisher confirms
/// (entrega "al menos una vez").
/// </summary>
public sealed class OutboxPublisherBackgroundService : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromSeconds(3);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RabbitMqOptions _options;
    private readonly ILogger<OutboxPublisherBackgroundService> _logger;

    public OutboxPublisherBackgroundService(
        IServiceScopeFactory scopeFactory,
        IOptions<RabbitMqOptions> options,
        ILogger<OutboxPublisherBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Habilitado)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublicarPendientesAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                TryLogWarning(ex, "[Outbox] Error al procesar mensajes pendientes.");
            }

            try
            {
                await Task.Delay(Intervalo, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                // Apagado normal del servicio.
            }
        }
    }

    private async Task PublicarPendientesAsync(CancellationToken stoppingToken)
    {
        using var scope = _scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ProcesadorOutbox>().PublicarPendientesAsync(stoppingToken);
    }

    private void TryLogWarning(Exception ex, string mensaje)
    {
        try
        {
            _logger.LogWarning(ex, mensaje);
        }
        catch
        {
            // El logger (p. ej. el proveedor EventLog en Windows) puede estar ya liberado
            // durante el apagado del host; no hay nada más que hacer con esto.
        }
    }
}
