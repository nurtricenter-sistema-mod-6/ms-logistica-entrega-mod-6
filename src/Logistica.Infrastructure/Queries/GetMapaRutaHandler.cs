using Joseco.DDD.Core.Results;
using Logistica.Application.Rutas.Queries;
using Logistica.Domain.Rutas;
using Logistica.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Logistica.Infrastructure.Queries;

internal sealed class GetMapaRutaHandler(LogisticaDbContext context) : IRequestHandler<GetMapaRutaQuery, string>
{
    public async Task<string> Handle(GetMapaRutaQuery request, CancellationToken cancellationToken)
    {
        var ruta = await context.Rutas
            .Include("_paradas")
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == request.RutaId, cancellationToken);

        request.Acceso?.Verificar(ruta?.RepartidorId.Value); // S4 (repartidor), before existence
        if (ruta is null)
            throw new DomainException(RutaErrors.RutaNoEncontrada());

        return MapaRutaHtmlBuilder.Construir(ruta);
    }
}
