namespace Logistica.Application.Abstractions;

// Puerto de salida de Application. Su implementacion es OutboxIntegrationEventPublisher
// (Infrastructure), que escribe el evento en el outbox dentro de la misma transaccion (M4).
public interface IIntegrationEventPublisher
{
    public Task PublishAsync<TIntegrationEvent>(TIntegrationEvent integrationEvent, CancellationToken ct = default)
        where TIntegrationEvent : notnull;
}
