using System.Text.Json;
using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Infrastructure.Correlacion;
using Logistica.Infrastructure.Inbox;
using Logistica.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Logistica.Infrastructure.Messaging;

// What the broker must do with a delivery once it has been processed.
public enum ResultadoProcesamiento
{
    Confirmado,
    Duplicado,
    AlDeadLetter,
    Reintentar
}

// Inbox + dispatch of one integration message, independent from RabbitMQ so it can be tested
// against a real database. REGLAS-MINIMAS M5: the inbox row and every write of the handler are
// committed in ONE database transaction, so a crash between them can never leave the effect
// applied without the inbox mark (or the mark without the effect).
public sealed class ProcesadorMensajeIntegracion(
    IServiceScopeFactory scopeFactory,
    ILogger<ProcesadorMensajeIntegracion> logger)
{
    public async Task<ResultadoProcesamiento> ProcesarAsync(
        string routingKey, string messageId, string json, bool redelivered, CancellationToken ct,
        string? correlationId = null)
    {
        // H3: the message correlation_id (or, if missing or invalid, its message_id) is the context
        // of the handler, so the outbox rows it writes inherit it.
        var id = ContextoDeCorrelacion.EsValido(correlationId) ? correlationId! : messageId;
        using var contexto = ContextoDeCorrelacion.Establecer(id);
        using var scopeDeLog = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id });

        try
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();

            if (await context.EventosProcesados.AnyAsync(e => e.MessageId == messageId, ct))
            {
                logger.LogInformation("[Inbox] Mensaje {MessageId} ({RoutingKey}) ya procesado; se ignora.", messageId, routingKey);
                return ResultadoProcesamiento.Duplicado;
            }

            var manejador = scope.ServiceProvider.GetServices<IManejadorEventoIntegracion>()
                .FirstOrDefault(m => m.RoutingKey == routingKey);
            if (manejador is null)
            {
                logger.LogError("[RabbitMQ] Sin manejador para '{RoutingKey}'; el mensaje va a la DLQ.", routingKey);
                return ResultadoProcesamiento.AlDeadLetter;
            }

            // The handler resolves the same scoped DbContext, so every SaveChanges it performs
            // (UnitOfWork, PaqueteRecibidoStore) joins this transaction.
            await using var transaccion = await context.Database.BeginTransactionAsync(ct);

            await manejador.ManejarAsync(json, ct);

            context.EventosProcesados.Add(new EventoProcesado
            {
                MessageId = messageId,
                RoutingKey = routingKey,
                Payload = json,
                RecibidoEn = DateTime.UtcNow,
            });
            await context.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            return ResultadoProcesamiento.Confirmado;
        }
        // M3: a payload that breaks the contract, including one a business rule rejects
        // (DomainException), goes straight to the DLQ: retrying it would fail the same way.
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or DomainException)
        {
            logger.LogError(ex, "[RabbitMQ] Mensaje {MessageId} ({RoutingKey}) no cumple el contrato; va a la DLQ.", messageId, routingKey);
            return ResultadoProcesamiento.AlDeadLetter;
        }
        catch (Exception ex)
        {
            // M3: a transient failure is retried once; a redelivery that fails again goes to the DLQ.
            logger.LogError(ex, "[RabbitMQ] Error procesando {MessageId} ({RoutingKey}); redelivered={Redelivered}.",
                messageId, routingKey, redelivered);
            return redelivered ? ResultadoProcesamiento.AlDeadLetter : ResultadoProcesamiento.Reintentar;
        }
    }
}
