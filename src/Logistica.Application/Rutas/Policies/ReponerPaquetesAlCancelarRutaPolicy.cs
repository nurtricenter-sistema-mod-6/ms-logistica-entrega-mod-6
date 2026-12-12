using Logistica.Application.Abstractions;
using Logistica.Domain.Rutas.Events;
using MediatR;

namespace Logistica.Application.Rutas.Policies;

// §8.2 DESIGN.md: lee los PaqueteId DEL EVENTO, no vuelve a cargar el agregado. Escribe sobre
// IPaqueteRecibidoStore, que solo modifica filas trackeadas: el cambio entra en el mismo
// SaveChangesAsync del UnitOfWork que cancela la ruta y libera al repartidor. Es idempotente:
// marcar POR_ASIGNAR un paquete ya POR_ASIGNAR no hace daño.
internal sealed class ReponerPaquetesAlCancelarRutaPolicy(IPaqueteRecibidoStore paquetesRecibidos)
    : INotificationHandler<RutaCancelada>
{
    public async Task Handle(RutaCancelada notification, CancellationToken cancellationToken)
    {
        if (notification.PaqueteIdsNoResueltos.Count == 0)
            return;

        var paqueteIds = notification.PaqueteIdsNoResueltos.Select(id => id.Value).ToList();

        await paquetesRecibidos.MarcarPorAsignarAsync(paqueteIds, cancellationToken); // I9 (RN-17)
    }
}
