using Joseco.DDD.Core.Results;
using Logistica.Domain.Rutas;
using Logistica.Domain.Rutas.Events;
using Logistica.Domain.Shared;
using Logistica.Domain.Tests.TestSupport;

namespace Logistica.Domain.Tests.Rutas;

// I15 (DESIGN.md §6.1, plan de adecuacion S15): stops of a cancelled contract or date leave a
// route only while it is PENDIENTE; the route stops being optimized, and an emptied route is cancelled.
[Trait("Capa", "Unit")]
public class RutaEntregaRetiroParadasTests
{
    private const string Motivo = "Contrato de catering cancelado";

    [Fact]
    public void RetirarParadas_en_ruta_pendiente_quita_las_paradas_y_emite_ParadasRetiradas_I15()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Pendiente(cantidadParadas: 3);
        var retirada = ruta.Paradas.First().PaqueteId;
        ruta.ClearDomainEvents();

        // Act
        var retiradas = ruta.RetirarParadas(new[] { retirada }, Motivo); // I15

        // Assert
        Assert.Equal(new[] { retirada }, retiradas);
        Assert.Equal(2, ruta.Paradas.Count);
        Assert.DoesNotContain(ruta.Paradas, p => p.PaqueteId == retirada);
        Assert.Equal(EstadoRuta.PENDIENTE, ruta.Estado);
        var evento = Assert.IsType<ParadasRetiradas>(Assert.Single(ruta.DomainEvents));
        Assert.Equal(ruta.RutaId, evento.RutaId);
        Assert.Equal(new[] { retirada }, evento.PaqueteIds);
        Assert.Equal(Motivo, evento.Motivo);
    }

    [Fact]
    public void RetirarParadas_en_ruta_optimizada_la_deja_sin_optimizar_y_no_se_puede_iniciar_I15_I3()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Optimizada(cantidadParadas: 2);

        // Act
        ruta.RetirarParadas(new[] { ruta.Paradas.First().PaqueteId }, Motivo); // I15

        // Assert
        Assert.Equal(0m, ruta.DistanciaTotalKm);
        Assert.Equal(0, ruta.TiempoEstimadoMin);
        Assert.All(ruta.Paradas, p => Assert.Equal(0, p.Orden));
        var excepcion = Assert.Throws<DomainException>(() => ruta.Iniciar()); // I3 (RN-13, RN-15)
        Assert.Equal("I3_RUTA_NO_OPTIMIZADA", excepcion.Error.Code);
    }

    [Fact]
    public void RetirarParadas_todas_cancela_la_ruta_con_el_motivo_I15_I13()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Pendiente(cantidadParadas: 2);
        var todas = ruta.Paradas.Select(p => p.PaqueteId).ToList();
        ruta.ClearDomainEvents();

        // Act
        ruta.RetirarParadas(todas, Motivo); // I15

        // Assert
        Assert.Empty(ruta.Paradas);
        Assert.Equal(EstadoRuta.CANCELADA, ruta.Estado);
        var cancelada = Assert.Single(ruta.DomainEvents.OfType<RutaCancelada>());
        Assert.Equal(Motivo, cancelada.Motivo);
        Assert.Empty(cancelada.PaqueteIdsNoResueltos);
    }

    [Fact]
    public void RetirarParadas_sin_coincidencias_no_cambia_nada_ni_emite_eventos_I15()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Optimizada(cantidadParadas: 2);
        var distancia = ruta.DistanciaTotalKm;
        ruta.ClearDomainEvents();

        // Act
        var retiradas = ruta.RetirarParadas(new[] { PaqueteId.New() }, Motivo); // I15

        // Assert
        Assert.Empty(retiradas);
        Assert.Equal(2, ruta.Paradas.Count);
        Assert.Equal(distancia, ruta.DistanciaTotalKm);
        Assert.Empty(ruta.DomainEvents);
    }

    [Fact]
    public void RetirarParadas_en_ruta_en_camino_lanza_I15_RUTA_NO_PENDIENTE_PARA_RETIRO()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.EnCamino(cantidadParadas: 1);

        // Act
        var excepcion = Assert.Throws<DomainException>(() =>
            ruta.RetirarParadas(new[] { ruta.Paradas.First().PaqueteId }, Motivo)); // I15

        // Assert
        Assert.Equal("I15_RUTA_NO_PENDIENTE_PARA_RETIRO", excepcion.Error.Code);
        Assert.Equal(ErrorType.Conflict, excepcion.Error.Type);
        Assert.Single(ruta.Paradas);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RetirarParadas_sin_motivo_lanza_I15_MOTIVO_REQUERIDO(string motivo)
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Pendiente(cantidadParadas: 1);

        // Act
        var excepcion = Assert.Throws<DomainException>(() =>
            ruta.RetirarParadas(new[] { ruta.Paradas.First().PaqueteId }, motivo)); // I15

        // Assert
        Assert.Equal("I15_MOTIVO_REQUERIDO", excepcion.Error.Code);
        Assert.Equal(ErrorType.Validation, excepcion.Error.Type);
        Assert.Single(ruta.Paradas);
    }
}
