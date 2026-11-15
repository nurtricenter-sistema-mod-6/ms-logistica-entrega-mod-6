namespace Logistica.Application.IntegrationEvents;

// catálogo de eventos (ESTADO-IMPLEMENTACION.md §5): tipo compartido, forma identica en los seis microservicios.
public sealed record CoordenadasDto(decimal Latitud, decimal Longitud);
