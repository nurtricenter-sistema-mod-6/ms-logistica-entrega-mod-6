using System.Net;
using Logistica.Application.Abstractions;
using Logistica.Application.IntegrationEvents;
using Logistica.Infrastructure.Correlacion;
using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Outbox;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Logistica.IntegrationTests.Flujos;

// H3: X-Correlation-Id end to end. The HTTP request echoes it (errors included), every outbox
// row stores the ambient id, and a consumed message sets it as the context of its handler, so
// the events the handler writes inherit it.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F15-Correlacion")]
public sealed class CorrelacionTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private const string Cabecera = "X-Correlation-Id";
    private const string RoutingKeyQueEmite = "test.emite_evento";
    private static readonly DateOnly Fecha = new(2025, 6, 15);

    private readonly WebApplicationFactory<Program> _factory;

    public CorrelacionTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped<IManejadorEventoIntegracion, ManejadorQueEmiteUnEvento>()));
    }

    [Fact]
    public async Task Peticion_con_id_valido_lo_devuelve_en_la_respuesta()
    {
        // Arrange
        var client = ClienteAdmin();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/repartidores");
        request.Headers.Add(Cabecera, "req-abc.123_X");

        // Act
        var response = await client.SendAsync(request);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("req-abc.123_X", Assert.Single(response.Headers.GetValues(Cabecera)));
    }

    [Fact]
    public async Task Peticion_sin_id_devuelve_uno_generado_de_32_hex()
    {
        // Arrange
        var client = ClienteAdmin();

        // Act
        var response = await client.GetAsync("/api/repartidores");

        // Assert
        Assert.Matches("^[0-9a-f]{32}$", Assert.Single(response.Headers.GetValues(Cabecera)));
    }

    [Theory]
    [InlineData("con espacios")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65
    public async Task Peticion_con_id_invalido_lo_reemplaza_por_uno_generado(string invalido)
    {
        // Arrange
        var client = ClienteAdmin();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/repartidores");
        request.Headers.TryAddWithoutValidation(Cabecera, invalido);

        // Act
        var response = await client.SendAsync(request);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Matches("^[0-9a-f]{32}$", Assert.Single(response.Headers.GetValues(Cabecera)));
    }

    [Fact]
    public async Task Respuesta_401_sin_token_tambien_trae_el_id()
    {
        // Arrange
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/repartidores");
        request.Headers.Add(Cabecera, "req-401");

        // Act
        var response = await client.SendAsync(request);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("req-401", Assert.Single(response.Headers.GetValues(Cabecera)));
    }

    [Fact]
    public async Task Respuesta_404_de_path_inexistente_tambien_trae_el_id()
    {
        // Arrange
        var client = ClienteAdmin();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/no-existe");
        request.Headers.Add(Cabecera, "req-404");

        // Act
        var response = await client.SendAsync(request);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("req-404", Assert.Single(response.Headers.GetValues(Cabecera)));
    }

    [Fact]
    public async Task Outbox_escrito_con_un_id_en_contexto_guarda_ese_id_en_la_fila()
    {
        // Arrange
        var rutaId = Guid.Parse("c0a1e000-0000-4000-8000-000000000001");

        // Act
        using (ContextoDeCorrelacion.Establecer("ctx-outbox-1"))
            await EscribirOutboxAsync(rutaId);

        // Assert
        Assert.Equal("ctx-outbox-1", (await FilaDeLaRutaAsync(rutaId)).CorrelationId);
    }

    [Fact]
    public async Task Outbox_escrito_sin_contexto_guarda_un_id_nuevo_no_vacio()
    {
        // Arrange
        var rutaId = Guid.Parse("c0a1e000-0000-4000-8000-000000000002");

        // Act
        await EscribirOutboxAsync(rutaId);

        // Assert
        Assert.Matches("^[0-9a-f]{32}$", (await FilaDeLaRutaAsync(rutaId)).CorrelationId);
    }

    [Fact]
    public async Task Mensaje_con_correlation_id_cuyo_manejador_escribe_outbox_la_fila_hereda_el_id()
    {
        // Arrange
        var rutaId = Guid.Parse("c0a1e000-0000-4000-8000-000000000003");
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        var resultado = await procesador.ProcesarAsync(
            RoutingKeyQueEmite, "msg-corr-1", rutaId.ToString(), redelivered: false, CancellationToken.None, correlationId: "corr-entrante-1");

        // Assert
        Assert.Equal(ResultadoProcesamiento.Confirmado, resultado);
        Assert.Equal("corr-entrante-1", (await FilaDeLaRutaAsync(rutaId)).CorrelationId);
    }

    [Theory]
    [InlineData(null, "c0a1e000-0000-4000-8000-000000000004")]
    [InlineData("con espacios", "c0a1e000-0000-4000-8000-000000000005")]
    public async Task Mensaje_sin_correlation_id_valido_usa_su_message_id(string? correlationId, string rutaIdTexto)
    {
        // Arrange
        var rutaId = Guid.Parse(rutaIdTexto);
        var messageId = $"msg-corr-{rutaId:N}";
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();

        // Act
        await procesador.ProcesarAsync(
            RoutingKeyQueEmite, messageId, rutaId.ToString(), redelivered: false, CancellationToken.None, correlationId: correlationId);

        // Assert
        Assert.Equal(messageId, (await FilaDeLaRutaAsync(rutaId)).CorrelationId);
    }

    private HttpClient ClienteAdmin()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TokenDePrueba.Generar("admin"));
        return client;
    }

    private async Task EscribirOutboxAsync(Guid rutaId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        await new OutboxIntegrationEventPublisher(db).PublishAsync(Evento(rutaId));
        await db.SaveChangesAsync();
    }

    private async Task<OutboxMessage> FilaDeLaRutaAsync(Guid rutaId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LogisticaDbContext>()
            .OutboxMessages.AsNoTracking().SingleAsync(m => m.Payload.Contains(rutaId.ToString()));
    }

    private static RutaOptimizadaGeneradaIntegrationEvent Evento(Guid rutaId) =>
        new(rutaId, Guid.Parse("c0a1e000-0000-4000-8000-0000000000ff"), Fecha, []);

    // Writes a ruta.optimizada row through the real outbox writer, like a handler whose effect
    // emits an integration event. The payload is the rutaId.
    private sealed class ManejadorQueEmiteUnEvento(LogisticaDbContext db) : IManejadorEventoIntegracion
    {
        public string RoutingKey => RoutingKeyQueEmite;

        public Task ManejarAsync(string payloadJson, CancellationToken ct) =>
            new OutboxIntegrationEventPublisher(db).PublishAsync(Evento(Guid.Parse(payloadJson)), ct);
    }
}
