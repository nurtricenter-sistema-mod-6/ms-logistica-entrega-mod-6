namespace Logistica.Application.IntegrationEvents;

// catálogo de eventos (ESTADO-IMPLEMENTACION.md §5) — BC5 -> BC6. §11.8 DESIGN.md: el DTO que lee
// PaquetesListosManejador y el contrato del evento son el MISMO tipo, sin traduccion
// intermedia. Sin sufijo IntegrationEvent: BC6 no tiene un evento de dominio homonimo con el que
// pueda colisionar.
public sealed record PaquetesListosParaEntrega(
    DateOnly Fecha,
    IReadOnlyCollection<PaqueteListoDto> Paquetes);
