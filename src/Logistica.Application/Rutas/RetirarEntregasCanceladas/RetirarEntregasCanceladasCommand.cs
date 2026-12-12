using MediatR;

namespace Logistica.Application.Rutas.RetirarEntregasCanceladas;

// §9.2.2 DESIGN.md: some delivery dates of one patient (calendario.cancelado) are no longer delivered.
internal sealed record RetirarEntregasCanceladasCommand(
    Guid PacienteId,
    IReadOnlyCollection<DateOnly> Fechas,
    string Motivo) : IRequest
{
    public static RetirarEntregasCanceladasCommand PorPacienteYFechas(Guid pacienteId, IReadOnlyCollection<DateOnly> fechas, string motivo) =>
        new(pacienteId, fechas, motivo);
}
