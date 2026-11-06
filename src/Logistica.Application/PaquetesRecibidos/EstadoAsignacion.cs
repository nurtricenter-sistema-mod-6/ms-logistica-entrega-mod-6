namespace Logistica.Application.PaquetesRecibidos;

// Local al read model (§5.5 DESIGN.md): no viaja en ningun contrato de integracion.
public enum EstadoAsignacion
{
    POR_ASIGNAR,
    ASIGNADO,
    DESCARTADO // §9.2.2: its contract or delivery date was cancelled; never assigned again
}
