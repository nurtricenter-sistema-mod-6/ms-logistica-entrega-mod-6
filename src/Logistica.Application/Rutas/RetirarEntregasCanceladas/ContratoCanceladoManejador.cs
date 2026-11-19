using System.Text.Json;
using Logistica.Application.Abstractions;
using MediatR;

namespace Logistica.Application.Rutas.RetirarEntregasCanceladas;

// contrato.cancelado (ms-contratos, camelCase, catalogo §5). Only a CATERING contract has
// deliveries; any other service type is ignored (§9.2.2 DESIGN.md). M7 (INC-36): snake_case is
// read as well.
public sealed class ContratoCanceladoManejador(ISender sender) : IManejadorEventoIntegracion
{
    public string RoutingKey => "contrato.cancelado";

    public Task ManejarAsync(string payloadJson, CancellationToken ct)
    {
        var evento = PayloadIntegracion.Deserializar<ContratoCanceladoPayload>(payloadJson)
            ?? throw new JsonException("Payload vacio para contrato.cancelado.");

        if (!string.Equals(evento.TipoServicio, "CATERING", StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;

        if (evento.ContratoId == Guid.Empty)
            throw new FormatException("contrato.cancelado sin contratoId.");

        return sender.Send(
            RetirarEntregasCanceladasCommand.PorContrato(evento.ContratoId, "Contrato de catering cancelado"), ct);
    }

    private sealed record ContratoCanceladoPayload(Guid ContratoId, string? TipoServicio);
}
