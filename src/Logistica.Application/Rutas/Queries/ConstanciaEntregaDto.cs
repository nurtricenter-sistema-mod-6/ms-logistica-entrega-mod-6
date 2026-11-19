using Logistica.Application.IntegrationEvents;
using Logistica.Domain.Shared;

namespace Logistica.Application.Rutas.Queries;

public sealed record ConstanciaEntregaDto(
    TipoConstancia Tipo,
    string UrlEvidencia,
    string ReceptorNombre,
    DateTimeOffset FechaHora, // returned at UTC-4 (S23, INC-9)
    CoordenadasDto? CoordenadasConfirmacion);
