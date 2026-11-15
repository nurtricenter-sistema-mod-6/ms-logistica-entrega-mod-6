namespace Logistica.Application.IntegrationEvents;

// catálogo de eventos (ESTADO-IMPLEMENTACION.md §5) — ParadaOrdenada
public sealed record ParadaOrdenadaDto(
    Guid ParadaId,
    int Orden,
    Guid PaqueteId,
    Guid PacienteId, // heredado de BC5, SIN transformar
    string PacienteNombre,
    DireccionGeoDto DireccionEntrega);
