using System.Text.Json;
using Logistica.Application.Rutas.RetirarEntregasCanceladas;
using MediatR;

namespace Logistica.Application.Tests.Rutas.RetirarEntregasCanceladas;

// §9.2.2 DESIGN.md: each consumer reads its producer's payload style (M7) and turns it into the
// same command. A payload that breaks the contract throws, so the processor sends it to the DLQ.
[Trait("Capa", "Unit")]
public class ManejadoresCancelacionTests
{
    private static readonly Guid ContratoId = Guid.Parse("2166c3eb-f819-47c9-81db-d25fc9ff03e6");
    private static readonly Guid PacienteId = Guid.Parse("55f79517-b62a-4255-ad31-a5493104b1ed");

    [Fact]
    public async Task ContratoCancelado_de_catering_se_confirma_sin_efecto()
    {
        // Arrange: R-5, catering cancels from today + 2 days and announces the dates in
        // calendario.cancelado; today's and tomorrow's stops are still delivered
        var json = $$"""{"contratoId":"{{ContratoId}}","pacienteId":"{{PacienteId}}","tipoServicio":"CATERING","facturaId":"{{Guid.Empty}}","fechaCancelacion":"2026-09-20","motivo":null}""";

        // Act
        var tarea = new ContratoCanceladoManejador().ManejarAsync(json, CancellationToken.None);

        // Assert
        Assert.True(tarea.IsCompletedSuccessfully);
        await tarea;
    }

    [Fact]
    public async Task CalendarioCancelado_envia_el_comando_por_paciente_y_fechas()
    {
        // Arrange
        var sender = new SenderFake();
        var json = $$"""{"calendario_id":"{{Guid.NewGuid()}}","paciente_id":"{{PacienteId}}","fechas_canceladas":["2026-09-27","2026-09-28"]}""";

        // Act
        await new CalendarioCanceladoManejador(sender).ManejarAsync(json, CancellationToken.None);

        // Assert
        var comando = Assert.IsType<RetirarEntregasCanceladasCommand>(Assert.Single(sender.Enviados));
                Assert.Equal(PacienteId, comando.PacienteId);
        Assert.Equal(new[] { new DateOnly(2026, 9, 27), new DateOnly(2026, 9, 28) }, comando.Fechas);
    }

    [Fact]
    public async Task CalendarioCancelado_en_camelCase_envia_el_comando_por_paciente_y_fechas()
    {
        // Arrange: M7, the consumer tolerates both styles
        var sender = new SenderFake();
        var json = $$"""{"calendarioId":"{{Guid.NewGuid()}}","pacienteId":"{{PacienteId}}","fechasCanceladas":["2026-09-27","2026-09-28"]}""";

        // Act
        await new CalendarioCanceladoManejador(sender).ManejarAsync(json, CancellationToken.None);

        // Assert
        var comando = Assert.IsType<RetirarEntregasCanceladasCommand>(Assert.Single(sender.Enviados));
        Assert.Equal(PacienteId, comando.PacienteId);
        Assert.Equal(new[] { new DateOnly(2026, 9, 27), new DateOnly(2026, 9, 28) }, comando.Fechas);
    }

    [Fact]
    public async Task CalendarioCancelado_sin_paciente_id_lanza_y_no_envia_nada()
    {
        // Arrange
        var sender = new SenderFake();
        var json = $$"""{"paciente_id":"{{Guid.Empty}}","fechas_canceladas":["2026-09-27"]}""";

        // Act
        await Assert.ThrowsAsync<FormatException>(() =>
            new CalendarioCanceladoManejador(sender).ManejarAsync(json, CancellationToken.None));

        // Assert
        Assert.Empty(sender.Enviados);
    }

    [Fact]
    public async Task CalendarioCancelado_con_json_invalido_lanza_JsonException()
    {
        // Arrange
        var sender = new SenderFake();

        // Act
        await Assert.ThrowsAsync<JsonException>(() =>
            new CalendarioCanceladoManejador(sender).ManejarAsync("{ roto", CancellationToken.None));

        // Assert
        Assert.Empty(sender.Enviados);
    }

    private sealed class SenderFake : ISender
    {
        public List<object> Enviados { get; } = new();

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
        {
            Enviados.Add(request!);
            return Task.CompletedTask;
        }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
