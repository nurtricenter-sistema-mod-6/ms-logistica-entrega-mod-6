using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.Application.Abstractions;
using Logistica.Infrastructure.Messaging;
using Logistica.Infrastructure.Outbox;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logistica.IntegrationTests.Flujos;

// REGLAS-MINIMAS M4 / K4 (plan de adecuacion P9): the outbox row is written in the same
// transaction as the aggregate. Unlike the other flows, this class keeps the REAL
// OutboxIntegrationEventPublisher (no capturing publisher) and reads outbox_messages from
// PostgreSQL. The relay (OutboxPublisherBackgroundService) stays off: RabbitMq:Habilitado=false.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F10-OutboxAtomico")]
public sealed class OutboxAtomicoTests : IClassFixture<LogisticaWebApplicationFactory>
{
    // Routing key from the catalog (ESTADO-IMPLEMENTACION.md §5).
    private const string RoutingKeyEntregaConfirmada = "entrega.confirmada";
    private static readonly DateOnly FechaEntrega = new(2025, 6, 15);

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public OutboxAtomicoTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IIntegrationEventPublisher>();
            services.AddScoped<IIntegrationEventPublisher, OutboxIntegrationEventPublisher>();
        }));
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenDePrueba.Generar("admin"));
    }

    [Fact]
    public async Task Confirmar_entrega_guarda_la_parada_ENTREGADO_y_una_fila_de_outbox_pendiente_con_el_evento()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var (rutaId, paradaId) = await PrecondicionHelper.CrearYIniciarRutaAsync(
            _client, repartidorId, paqueteId, FechaEntrega);

        // Act
        var response = await ConfirmarEntregaAsync(rutaId, paradaId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ENTREGADO", await LeerEstadoParadaAsync(rutaId, paradaId));

        var filas = await FilasEntregaConfirmadaDeLaParadaAsync(paradaId);
        var fila = Assert.Single(filas);
        Assert.Equal("EntregaConfirmadaIntegrationEvent", fila.Tipo);
        Assert.Equal(RoutingKeyEntregaConfirmada, fila.RoutingKey);
        Assert.Null(fila.ProcesadoEn); // pending: the relay has not published it yet
        Assert.NotEqual(Guid.Empty, fila.Id);

        using var payload = JsonDocument.Parse(fila.Payload);
        Assert.Equal(rutaId, payload.RootElement.GetProperty("rutaId").GetGuid());
        Assert.Equal(paradaId, payload.RootElement.GetProperty("paradaId").GetGuid());
        Assert.Equal(paqueteId, payload.RootElement.GetProperty("paqueteId").GetGuid());
        Assert.Equal("Receptor Outbox",
            payload.RootElement.GetProperty("constancia").GetProperty("receptorNombre").GetString());
    }

    [Fact]
    public async Task Confirmar_otra_vez_la_misma_parada_devuelve_409_y_no_escribe_otra_fila_de_outbox()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var (rutaId, paradaId) = await PrecondicionHelper.CrearYIniciarRutaAsync(
            _client, repartidorId, paqueteId, FechaEntrega);
        var primera = await ConfirmarEntregaAsync(rutaId, paradaId);
        Assert.Equal(HttpStatusCode.OK, primera.StatusCode);
        var totalAntes = await ContarFilasOutboxAsync();

        // Act
        var segunda = await ConfirmarEntregaAsync(rutaId, paradaId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, segunda.StatusCode);
        var error = await segunda.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("I4_TRANSICION_INVALIDA", error.GetProperty("codigo").GetString());
        Assert.Equal(totalAntes, await ContarFilasOutboxAsync());
        Assert.Single(await FilasEntregaConfirmadaDeLaParadaAsync(paradaId));
    }

    private async Task<HttpResponseMessage> ConfirmarEntregaAsync(Guid rutaId, Guid paradaId)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("FOTO"), "Tipo");
        form.Add(new StringContent("Receptor Outbox"), "ReceptorNombre");
        var archivo = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        archivo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(archivo, "Archivo", "evidencia.png");

        return await _client.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/confirmar", form);
    }

    private async Task<string?> LeerEstadoParadaAsync(Guid rutaId, Guid paradaId)
    {
        var ruta = await _client.GetFromJsonAsync<JsonElement>($"/api/rutas/{rutaId}");
        return ruta.GetProperty("paradas").EnumerateArray()
            .Single(p => p.GetProperty("paradaId").GetGuid() == paradaId)
            .GetProperty("estado").GetString();
    }

    private async Task<List<OutboxMessage>> FilasEntregaConfirmadaDeLaParadaAsync(Guid paradaId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        var filas = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.RoutingKey == RoutingKeyEntregaConfirmada)
            .ToListAsync();

        return filas
            .Where(m => JsonDocument.Parse(m.Payload).RootElement.GetProperty("paradaId").GetGuid() == paradaId)
            .ToList();
    }

    private async Task<int> ContarFilasOutboxAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        return await db.OutboxMessages.CountAsync();
    }
}
