namespace Logistica.Application.IntegrationEvents;

// catálogo de eventos (ESTADO-IMPLEMENTACION.md §5): las coordenadas van ANIDADAS, no aplanadas.
public sealed record DireccionGeoDto(
    string Calle,
    string Zona,
    string Ciudad,
    string? Referencia,
    CoordenadasDto Coordenadas);
