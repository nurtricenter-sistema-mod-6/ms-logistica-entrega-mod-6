namespace Logistica.Infrastructure.Outbox;

/// <summary>
/// Fila de la tabla OutboxMessages: implementa el patrón Transactional Outbox.
/// Se inserta en la MISMA transacción que el cambio de negocio (ver EfOutboxWriter),
/// y un proceso aparte (OutboxPublisherBackgroundService) la publica a RabbitMQ y la
/// marca como procesada. Así se evita el problema de "doble escritura": si el proceso
/// cae justo después de guardar en la base, el evento no se pierde, solo se reintenta.
/// </summary>
public class OutboxMessage
{
    public Guid Id { get; set; }
    public string Tipo { get; set; } = string.Empty;
    public string RoutingKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTime OcurridoEn { get; set; }
    public DateTime? ProcesadoEn { get; set; }

    // Fallos de publicación con el broker disponible. Al llegar al tope del relay la fila
    // se aparta (FallidoEn) para que no bloquee a las que vienen detrás.
    public int Intentos { get; set; }
    public string? UltimoError { get; set; }
    public DateTime? FallidoEn { get; set; }

    // H3: id de correlación del contexto que escribió la fila; el relay lo publica como la
    // propiedad AMQP correlation_id. Nulo solo en filas anteriores a la columna.
    public string? CorrelationId { get; set; }
}
