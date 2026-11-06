using Joseco.DDD.Core.Abstractions;

namespace Logistica.Domain.Rutas;

// I9 se resuelve contra el store de paquetes recibidos, no contra las rutas (§14.4 del DESIGN.md).
public interface IRutaEntregaRepository : IRepository<RutaEntrega>
{
    // I15 (§9.2.2 DESIGN.md): only PENDIENTE routes can give up stops of a cancelled contract
    // or date. Returned tracked, with their stops, so the UnitOfWork persists the change.
    public Task<IReadOnlyCollection<RutaEntrega>> ObtenerPendientesAsync(CancellationToken ct = default);
}
