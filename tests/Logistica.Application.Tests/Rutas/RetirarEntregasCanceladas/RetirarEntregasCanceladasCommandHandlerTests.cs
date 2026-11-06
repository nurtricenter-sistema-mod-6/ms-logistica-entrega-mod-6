using Logistica.Application.PaquetesRecibidos;
using Logistica.Application.Rutas.RetirarEntregasCanceladas;
using Logistica.Application.Tests.TestSupport;
using Logistica.Domain.Rutas;
using Logistica.Domain.Shared;

namespace Logistica.Application.Tests.Rutas.RetirarEntregasCanceladas;

// §9.2.2 DESIGN.md (plan de adecuacion S15): a cancelled contract or delivery date discards
// unassigned packages and removes pending stops from PENDIENTE routes (I15). EN_CAMINO is untouched.
[Trait("Capa", "Unit")]
public class RetirarEntregasCanceladasCommandHandlerTests
{
    private static readonly DateOnly Fecha = new(2026, 9, 27);
    private const string Motivo = "Contrato de catering cancelado";

    private readonly PaqueteRecibidoStoreFake _paquetes = new();
    private readonly RutaEntregaRepositoryFake _rutas = new();
    private readonly UnitOfWorkFake _unitOfWork = new();

    private RetirarEntregasCanceladasCommandHandler Handler() => new(_paquetes, _rutas, _unitOfWork);

    [Fact]
    public async Task Handle_por_contrato_descarta_los_paquetes_por_asignar_de_ese_contrato()
    {
        // Arrange
        var contratoId = Guid.NewGuid();
        var delContrato = PaqueteRecibidoBuilder.PorAsignar() with { ContratoCateringId = contratoId };
        var deOtro = PaqueteRecibidoBuilder.PorAsignar();
        _paquetes.Agregar(delContrato);
        _paquetes.Agregar(deOtro);

        // Act
        await Handler().Handle(RetirarEntregasCanceladasCommand.PorContrato(contratoId, Motivo), CancellationToken.None);

        // Assert
        Assert.Equal(EstadoAsignacion.DESCARTADO, _paquetes.Paquetes.Single(p => p.PaqueteId == delContrato.PaqueteId).Estado);
        Assert.Equal(EstadoAsignacion.POR_ASIGNAR, _paquetes.Paquetes.Single(p => p.PaqueteId == deOtro.PaqueteId).Estado);
        Assert.True(_unitOfWork.Committed);
    }

    [Fact]
    public async Task Handle_por_paciente_y_fechas_descarta_solo_las_fechas_canceladas()
    {
        // Arrange
        var pacienteId = Guid.NewGuid();
        var cancelado = PaqueteRecibidoBuilder.PorAsignar(fechaEntrega: Fecha) with { PacienteId = pacienteId };
        var otraFecha = PaqueteRecibidoBuilder.PorAsignar(fechaEntrega: Fecha.AddDays(1)) with { PacienteId = pacienteId };
        _paquetes.Agregar(cancelado);
        _paquetes.Agregar(otraFecha);

        // Act
        await Handler().Handle(
            RetirarEntregasCanceladasCommand.PorPacienteYFechas(pacienteId, new[] { Fecha }, Motivo), CancellationToken.None);

        // Assert
        Assert.Equal(EstadoAsignacion.DESCARTADO, _paquetes.Paquetes.Single(p => p.PaqueteId == cancelado.PaqueteId).Estado);
        Assert.Equal(EstadoAsignacion.POR_ASIGNAR, _paquetes.Paquetes.Single(p => p.PaqueteId == otraFecha.PaqueteId).Estado);
    }

    [Fact]
    public async Task Handle_retira_la_parada_de_una_ruta_pendiente_y_descarta_su_paquete_I15()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Pendiente(cantidadParadas: 2);
        await _rutas.AddAsync(ruta);
        var parada = ruta.Paradas.First();
        var asignado = PaqueteRecibidoBuilder.PorAsignar(parada.PaqueteId.Value) with
        {
            ContratoCateringId = parada.ContratoCateringId.Value,
            Estado = EstadoAsignacion.ASIGNADO,
        };
        _paquetes.Agregar(asignado);

        // Act
        await Handler().Handle(
            RetirarEntregasCanceladasCommand.PorContrato(parada.ContratoCateringId.Value, Motivo), CancellationToken.None);

        // Assert
        Assert.Single(ruta.Paradas);
        Assert.DoesNotContain(ruta.Paradas, p => p.PaqueteId == parada.PaqueteId); // I15
        Assert.Equal(EstadoAsignacion.DESCARTADO, Assert.Single(_paquetes.Paquetes).Estado);
        Assert.True(_unitOfWork.Committed);
    }

    [Fact]
    public async Task Handle_no_toca_una_ruta_en_camino_y_el_paquete_sigue_asignado()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.EnCamino(cantidadParadas: 1);
        await _rutas.AddAsync(ruta);
        var parada = ruta.Paradas.Single();
        _paquetes.Agregar(PaqueteRecibidoBuilder.PorAsignar(parada.PaqueteId.Value) with
        {
            ContratoCateringId = parada.ContratoCateringId.Value,
            Estado = EstadoAsignacion.ASIGNADO,
        });

        // Act
        await Handler().Handle(
            RetirarEntregasCanceladasCommand.PorContrato(parada.ContratoCateringId.Value, Motivo), CancellationToken.None);

        // Assert
        Assert.Single(ruta.Paradas);
        Assert.Equal(EstadoRuta.EN_CAMINO, ruta.Estado);
        Assert.Equal(EstadoAsignacion.ASIGNADO, Assert.Single(_paquetes.Paquetes).Estado);
    }

    [Fact]
    public async Task Handle_dos_veces_con_la_misma_cancelacion_aplica_el_efecto_una_sola_vez()
    {
        // Arrange
        var ruta = RutaEntregaBuilder.Pendiente(cantidadParadas: 2);
        await _rutas.AddAsync(ruta);
        var parada = ruta.Paradas.First();
        _paquetes.Agregar(PaqueteRecibidoBuilder.PorAsignar(parada.PaqueteId.Value) with
        {
            ContratoCateringId = parada.ContratoCateringId.Value,
            Estado = EstadoAsignacion.ASIGNADO,
        });
        var comando = RetirarEntregasCanceladasCommand.PorContrato(parada.ContratoCateringId.Value, Motivo);

        // Act
        await Handler().Handle(comando, CancellationToken.None);
        await Handler().Handle(comando, CancellationToken.None);

        // Assert
        Assert.Single(ruta.Paradas);
        Assert.Equal(EstadoRuta.PENDIENTE, ruta.Estado);
        Assert.Equal(EstadoAsignacion.DESCARTADO, Assert.Single(_paquetes.Paquetes).Estado);
    }

    [Fact]
    public async Task Handle_sin_coincidencias_no_cambia_nada()
    {
        // Arrange
        var paquete = PaqueteRecibidoBuilder.PorAsignar();
        _paquetes.Agregar(paquete);

        // Act
        await Handler().Handle(RetirarEntregasCanceladasCommand.PorContrato(Guid.NewGuid(), Motivo), CancellationToken.None);

        // Assert
        Assert.Equal(EstadoAsignacion.POR_ASIGNAR, Assert.Single(_paquetes.Paquetes).Estado);
    }
}
