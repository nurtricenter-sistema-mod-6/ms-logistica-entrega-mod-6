using Logistica.Domain.Shared;

namespace Logistica.Application.IntegrationEvents;

// catálogo de eventos (ESTADO-IMPLEMENTACION.md §5) — Constancia, ANIDADA dentro de EntregaConfirmadaIntegrationEvent.
// coordenadasConfirmacion EXISTE en el payload aunque su valor sea null.
public sealed record ConstanciaDto(
    TipoConstancia Tipo,
    string UrlEvidencia,
    string ReceptorNombre,
    DateTime FechaHora,
    CoordenadasDto? CoordenadasConfirmacion);
