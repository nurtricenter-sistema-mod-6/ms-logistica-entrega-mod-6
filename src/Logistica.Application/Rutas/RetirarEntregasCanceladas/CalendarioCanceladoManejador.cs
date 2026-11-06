using System.Text.Json;
using System.Text.Json.Serialization;
using Logistica.Application.Abstractions;
using MediatR;

namespace Logistica.Application.Rutas.RetirarEntregasCanceladas;

// calendario.cancelado (ms-catering, snake_case, catalogo §5): the listed dates of this patient
// are no longer delivered (§9.2.2 DESIGN.md).
public sealed class CalendarioCanceladoManejador(ISender sender) : IManejadorEventoIntegracion
{
    public string RoutingKey => "calendario.cancelado";

    public Task ManejarAsync(string payloadJson, CancellationToken ct)
    {
        var evento = JsonSerializer.Deserialize<CalendarioCanceladoPayload>(payloadJson)
            ?? throw new JsonException("Payload vacio para calendario.cancelado.");

        if (evento.PacienteId == Guid.Empty)
            throw new FormatException("calendario.cancelado sin paciente_id.");

        var fechas = evento.FechasCanceladas ?? new List<DateOnly>();
        if (fechas.Count == 0)
            return Task.CompletedTask;

        return sender.Send(
            RetirarEntregasCanceladasCommand.PorPacienteYFechas(evento.PacienteId, fechas, "Calendario de entrega cancelado"), ct);
    }

    private sealed record CalendarioCanceladoPayload(
        [property: JsonPropertyName("paciente_id")] Guid PacienteId,
        [property: JsonPropertyName("fechas_canceladas")] List<DateOnly>? FechasCanceladas);
}
