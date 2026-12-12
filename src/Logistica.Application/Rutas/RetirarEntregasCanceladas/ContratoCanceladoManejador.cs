using Logistica.Application.Abstractions;

namespace Logistica.Application.Rutas.RetirarEntregasCanceladas;

// contrato.cancelado (ms-contratos, catalogo §5): confirmed without effect (R-5). Catering cancels
// the calendar from today + 2 days (rule of 2 days of anticipation) and announces exactly those
// dates in calendario.cancelado, which is what removes stops here. Today's and tomorrow's
// deliveries are still delivered. The handler stays registered so the durable queue binding
// keeps being acknowledged instead of sending every message to the DLQ.
public sealed class ContratoCanceladoManejador : IManejadorEventoIntegracion
{
    public string RoutingKey => "contrato.cancelado";

    public Task ManejarAsync(string payloadJson, CancellationToken ct) => Task.CompletedTask;
}
