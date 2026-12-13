using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Logistica.Infrastructure.Outbox;

/// <summary>
/// Un ciclo del relay: toma un lote de filas pendientes en orden de OcurridoEn, las publica y
/// las marca como procesadas. Un fallo con el broker disponible suma un intento y corta el lote
/// (se conserva el orden); al llegar a TopeIntentos la fila se marca FallidoEn y el lote sigue.
/// </summary>
public sealed class ProcesadorOutbox
{
    public const int Lote = 20;
    public const int TopeIntentos = 10;

    private readonly LogisticaDbContext _context;
    private readonly IPublicadorOutbox _publicador;
    private readonly TimeProvider _reloj;
    private readonly ILogger<ProcesadorOutbox> _logger;

    public ProcesadorOutbox(
        LogisticaDbContext context,
        IPublicadorOutbox publicador,
        TimeProvider reloj,
        ILogger<ProcesadorOutbox> logger)
    {
        _context = context;
        _publicador = publicador;
        _reloj = reloj;
        _logger = logger;
    }

    /// <summary>Publica un lote de pendientes. Devuelve cuántos se publicaron.</summary>
    public async Task<int> PublicarPendientesAsync(CancellationToken ct)
    {
        // La transacción sostiene el bloqueo de las filas hasta marcarlas: FOR UPDATE SKIP LOCKED
        // hace que, con varias réplicas, cada fila la tome un solo relay.
        await using var transaccion = await _context.Database.BeginTransactionAsync(ct);

        var pendientes = await _context.OutboxMessages
            .FromSqlRaw(
                """
                SELECT * FROM outbox_messages
                WHERE procesado_en IS NULL AND fallido_en IS NULL
                ORDER BY ocurrido_en
                LIMIT {0}
                FOR UPDATE SKIP LOCKED
                """,
                Lote)
            .ToListAsync(ct);

        if (pendientes.Count == 0)
            return 0;

        try
        {
            _publicador.AsegurarConexion();
        }
        catch (Exception ex)
        {
            // Broker caído: no es culpa de ninguna fila, así que no se cuentan intentos.
            _logger.LogWarning(ex, "[Outbox] Broker no disponible; se reintentará en el siguiente ciclo.");
            return 0;
        }

        var publicados = 0;
        foreach (var mensaje in pendientes)
        {
            try
            {
                await _publicador.PublishRawAsync(mensaje.RoutingKey, mensaje.Payload, mensaje.Id.ToString(),
                    // H3: una fila anterior a la columna sale con su message_id.
                    mensaje.CorrelationId ?? mensaje.Id.ToString(), ct);
                mensaje.ProcesadoEn = _reloj.GetUtcNow().UtcDateTime;
                publicados++;

                _logger.LogInformation(
                    "[Outbox] Publicado {Tipo} (routingKey={RoutingKey}, outboxId={Id}, correlationId={CorrelationId}).",
                    mensaje.Tipo, mensaje.RoutingKey, mensaje.Id, mensaje.CorrelationId ?? mensaje.Id.ToString());
            }
            catch (Exception ex)
            {
                mensaje.Intentos++;
                mensaje.UltimoError = Truncar($"{ex.GetType().Name}: {ex.Message}");

                if (mensaje.Intentos >= TopeIntentos)
                {
                    // Fila envenenada: se aparta para que no bloquee a las que vienen detrás.
                    mensaje.FallidoEn = _reloj.GetUtcNow().UtcDateTime;
                    _logger.LogError(
                        ex,
                        "[Outbox] El mensaje {Id} ({Tipo}, routingKey={RoutingKey}) falló {Intentos} veces y se marcó como fallido.",
                        mensaje.Id, mensaje.Tipo, mensaje.RoutingKey, mensaje.Intentos);
                    continue;
                }

                _logger.LogWarning(
                    ex,
                    "[Outbox] No se pudo publicar el mensaje {Id} ({RoutingKey}), intento {Intentos}; se reintentará en el siguiente ciclo.",
                    mensaje.Id, mensaje.RoutingKey, mensaje.Intentos);

                // Se corta el lote para conservar el orden de publicación.
                break;
            }
        }

        await _context.SaveChangesAsync(ct);
        await transaccion.CommitAsync(ct);
        return publicados;
    }

    private static string Truncar(string texto) => texto.Length <= 500 ? texto : texto[..500];
}
