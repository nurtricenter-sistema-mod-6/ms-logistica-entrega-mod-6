using MediatR;

namespace Logistica.Application.Rutas.RetirarEntregasCanceladas;

// §9.2.2 DESIGN.md: either a whole catering contract (contrato.cancelado) or some delivery
// dates of one patient (calendario.cancelado) are no longer delivered.
internal sealed record RetirarEntregasCanceladasCommand(
    Guid? ContratoCateringId,
    Guid? PacienteId,
    IReadOnlyCollection<DateOnly> Fechas,
    string Motivo) : IRequest
{
    public static RetirarEntregasCanceladasCommand PorContrato(Guid contratoCateringId, string motivo) =>
        new(contratoCateringId, null, Array.Empty<DateOnly>(), motivo);

    public static RetirarEntregasCanceladasCommand PorPacienteYFechas(Guid pacienteId, IReadOnlyCollection<DateOnly> fechas, string motivo) =>
        new(null, pacienteId, fechas, motivo);
}
