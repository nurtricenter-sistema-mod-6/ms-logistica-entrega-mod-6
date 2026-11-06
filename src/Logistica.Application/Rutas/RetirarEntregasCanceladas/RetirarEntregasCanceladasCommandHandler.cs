using Joseco.DDD.Core.Abstractions;
using Logistica.Application.Abstractions;
using Logistica.Application.PaquetesRecibidos;
using Logistica.Domain.Rutas;
using Logistica.Domain.Shared;
using MediatR;

namespace Logistica.Application.Rutas.RetirarEntregasCanceladas;

// §9.2.2 DESIGN.md (plan de adecuacion S15). Idempotent: a second cancellation finds the
// packages already DESCARTADO and the stops already gone, so it changes nothing.
internal sealed class RetirarEntregasCanceladasCommandHandler(
    IPaqueteRecibidoStore paquetesRecibidos,
    IRutaEntregaRepository rutas,
    IUnitOfWork unitOfWork) : IRequestHandler<RetirarEntregasCanceladasCommand>
{
    public async Task Handle(RetirarEntregasCanceladasCommand request, CancellationToken cancellationToken)
    {
        var afectados = request.ContratoCateringId is { } contratoId
            ? await paquetesRecibidos.ObtenerPorContratoAsync(contratoId, cancellationToken)
            : await paquetesRecibidos.ObtenerPorPacienteYFechasAsync(request.PacienteId!.Value, request.Fechas, cancellationToken);

        var descartar = afectados
            .Where(p => p.Estado == EstadoAsignacion.POR_ASIGNAR)
            .Select(p => p.PaqueteId)
            .ToList();

        var asignados = afectados
            .Where(p => p.Estado == EstadoAsignacion.ASIGNADO)
            .Select(p => PaqueteId.From(p.PaqueteId))
            .ToList();

        if (asignados.Count > 0)
        {
            foreach (var ruta in await rutas.ObtenerPendientesAsync(cancellationToken))
            {
                var retiradas = ruta.RetirarParadas(asignados, request.Motivo); // I15
                descartar.AddRange(retiradas.Select(id => id.Value));
            }
        }

        // An EN_CAMINO route keeps its stop: the package already left and the courier reports
        // the incidence (§9.2.2). Its package stays ASIGNADO.
        await paquetesRecibidos.MarcarDescartadosAsync(descartar, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }
}
