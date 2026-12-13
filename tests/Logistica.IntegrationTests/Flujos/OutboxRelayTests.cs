using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Outbox;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Logistica.IntegrationTests.Flujos;

// K4 (M4): el relay del outbox contra PostgreSQL real, con un publicador falso en lugar del broker.
// Tope de intentos (una fila envenenada no bloquea la cola) y FOR UPDATE SKIP LOCKED (cada fila
// la publica una sola réplica).
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F12-RelayOutbox")]
public sealed class OutboxRelayTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateTime Base = new(2026, 3, 10, 16, 0, 0, DateTimeKind.Utc);

    private readonly LogisticaWebApplicationFactory _factory;

    public OutboxRelayTests(LogisticaWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task FilaQueFallaSiempre_TrasElTope_SeMarcaFallidaYLaSiguienteSePublica()
    {
        var (envenenada, siguiente) = await SembrarDosFilasAsync();
        var publicador = new PublicadorFalso { FallaSiempre = { envenenada } };

        for (var i = 0; i < ProcesadorOutbox.TopeIntentos; i++)
            await EjecutarCicloAsync(publicador);

        var filaEnvenenada = await LeerAsync(envenenada);
        Assert.Equal(ProcesadorOutbox.TopeIntentos, filaEnvenenada.Intentos);
        Assert.NotNull(filaEnvenenada.FallidoEn);
        Assert.Null(filaEnvenenada.ProcesadoEn);
        Assert.NotNull((await LeerAsync(siguiente)).ProcesadoEn);
        Assert.Equal([siguiente], publicador.Publicados);
    }

    [Fact]
    public async Task BrokerCaido_NoIncrementaIntentos()
    {
        var (primera, _) = await SembrarDosFilasAsync();
        var publicador = new PublicadorFalso { BrokerCaido = true };

        await EjecutarCicloAsync(publicador);

        var fila = await LeerAsync(primera);
        Assert.Equal(0, fila.Intentos);
        Assert.Null(fila.UltimoError);
        Assert.Null(fila.ProcesadoEn);
        Assert.Empty(publicador.Publicados);
    }

    [Fact]
    public async Task FallaUnaVez_IncrementaIntentosYGuardaUltimoError_SinPublicarLasSiguientes()
    {
        var (primera, siguiente) = await SembrarDosFilasAsync();
        var publicador = new PublicadorFalso { FallaSiempre = { primera } };

        await EjecutarCicloAsync(publicador);

        var fila = await LeerAsync(primera);
        Assert.Equal(1, fila.Intentos);
        Assert.Contains("nack simulado", fila.UltimoError);
        Assert.Null(fila.FallidoEn);
        Assert.Null((await LeerAsync(siguiente)).ProcesadoEn);
        Assert.Empty(publicador.Publicados);
    }

    [Fact]
    public async Task DosProcesadoresConcurrentes_CadaFilaSePublicaUnaVez()
    {
        var (primera, siguiente) = await SembrarDosFilasAsync();
        var publicador = new PublicadorFalso { Compuerta = new TaskCompletionSource() };

        // El primer ciclo toma las filas y queda detenido en la compuerta, con la transacción abierta.
        var cicloA = EjecutarCicloAsync(publicador);
        await publicador.PrimeraPublicacionIniciada.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await EjecutarCicloAsync(publicador);
        publicador.Compuerta.SetResult();
        await cicloA;

        Assert.Equal(new[] { primera, siguiente }.Order(), publicador.Publicados.Order());
    }

    // H3: el relay publica la propiedad AMQP correlation_id con el valor guardado en la fila.
    [Fact]
    public async Task FilaConCorrelationId_SePublicaConEseId()
    {
        // Arrange
        var (primera, _) = await SembrarDosFilasAsync(correlationIdPrimera: "corr-relay-1");
        var publicador = new PublicadorFalso();

        // Act
        await EjecutarCicloAsync(publicador);

        // Assert
        Assert.Equal("corr-relay-1", publicador.CorrelationIds[primera]);
    }

    // H3: una fila anterior a la columna (correlation_id nulo) sale con su message_id.
    [Fact]
    public async Task FilaSinCorrelationId_SePublicaConElIdDeLaFila()
    {
        // Arrange
        var (primera, _) = await SembrarDosFilasAsync();
        var publicador = new PublicadorFalso();

        // Act
        await EjecutarCicloAsync(publicador);

        // Assert
        Assert.Equal(primera.ToString(), publicador.CorrelationIds[primera]);
    }

    // Deja sin pendientes la base compartida por la clase y siembra dos filas en orden.
    private async Task<(Guid Primera, Guid Siguiente)> SembrarDosFilasAsync(string? correlationIdPrimera = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        await db.OutboxMessages
            .Where(m => m.ProcesadoEn == null && m.FallidoEn == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ProcesadoEn, Base));

        var primera = Guid.NewGuid();
        var siguiente = Guid.NewGuid();
        db.OutboxMessages.AddRange(
            Fila(primera, Base.AddMinutes(1), correlationIdPrimera),
            Fila(siguiente, Base.AddMinutes(2)));
        await db.SaveChangesAsync();
        return (primera, siguiente);
    }

    private static OutboxMessage Fila(Guid id, DateTime ocurridoEn, string? correlationId = null) => new()
    {
        Id = id,
        CorrelationId = correlationId,
        Tipo = "PruebaRelay",
        RoutingKey = "prueba.relay",
        Payload = "{}",
        OcurridoEn = ocurridoEn,
    };

    private async Task EjecutarCicloAsync(PublicadorFalso publicador)
    {
        using var scope = _factory.Services.CreateScope();
        var procesador = new ProcesadorOutbox(
            scope.ServiceProvider.GetRequiredService<LogisticaDbContext>(),
            publicador,
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            NullLogger<ProcesadorOutbox>.Instance);
        await procesador.PublicarPendientesAsync(CancellationToken.None);
    }

    private async Task<OutboxMessage> LeerAsync(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LogisticaDbContext>()
            .OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == id);
    }

    private sealed class PublicadorFalso : IPublicadorOutbox
    {
        private readonly List<Guid> _publicados = [];
        private readonly Dictionary<Guid, string> _correlationIds = [];
        private int _publicacionesIniciadas;

        public bool BrokerCaido { get; init; }
        public HashSet<Guid> FallaSiempre { get; } = [];
        public TaskCompletionSource? Compuerta { get; init; }
        public TaskCompletionSource PrimeraPublicacionIniciada { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<Guid> Publicados
        {
            get { lock (_publicados) return _publicados.ToList(); }
        }

        public IReadOnlyDictionary<Guid, string> CorrelationIds
        {
            get { lock (_publicados) return new Dictionary<Guid, string>(_correlationIds); }
        }

        public void AsegurarConexion()
        {
            if (BrokerCaido)
                throw new InvalidOperationException("broker caído simulado");
        }

        public async Task PublishRawAsync(string routingKey, string jsonPayload, string messageId, string correlationId, CancellationToken cancellationToken = default)
        {
            AsegurarConexion();
            var id = Guid.Parse(messageId);
            if (FallaSiempre.Contains(id))
                throw new InvalidOperationException("nack simulado");

            // Solo la primera publicación espera en la compuerta; las demás pasan de largo.
            if (Interlocked.Increment(ref _publicacionesIniciadas) == 1)
            {
                PrimeraPublicacionIniciada.TrySetResult();
                if (Compuerta is not null)
                    await Compuerta.Task;
            }

            lock (_publicados)
            {
                _publicados.Add(id);
                _correlationIds[id] = correlationId;
            }
        }
    }
}
