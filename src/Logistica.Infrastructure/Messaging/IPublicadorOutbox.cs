namespace Logistica.Infrastructure.Messaging;

/// <summary>
/// Lo que el relay del outbox necesita del broker. AsegurarConexion separa "el broker no está"
/// (no consume intentos de ninguna fila) de "este mensaje no se pudo publicar" (sí los consume).
/// </summary>
public interface IPublicadorOutbox
{
	public void AsegurarConexion();

	public Task PublishRawAsync(string routingKey, string jsonPayload, string messageId, string correlationId, CancellationToken cancellationToken = default);
}
