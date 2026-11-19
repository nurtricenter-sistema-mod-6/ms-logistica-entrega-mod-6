using Logistica.Domain.Shared;

namespace Logistica.Application.Rutas.Queries;

public sealed record IncidenciaEntregaDto(
    MotivoIncidencia Motivo,
    string Descripcion,
    DateTimeOffset FechaHora, // returned at UTC-4 (S23, INC-9)
    string? UrlFoto);
