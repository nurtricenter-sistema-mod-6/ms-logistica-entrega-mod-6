using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.Infrastructure.Messaging;
using Logistica.IntegrationTests.Setup;
using Microsoft.Extensions.DependencyInjection;

namespace Logistica.IntegrationTests.Flujos;

// §9.2.2 DESIGN.md (plan de adecuacion S15, I15): contrato.cancelado and calendario.cancelado
// arrive through the broker processor and change routes and packages in the real database.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F5-Cancelaciones")]
public sealed class CancelacionesTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 7, 10);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly LogisticaWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public CancelacionesTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task ContratoCancelado_retira_su_parada_de_la_ruta_pendiente_y_descarta_el_paquete()
    {
        // Arrange
        var contratoCancelado = Guid.Parse("c0000000-0000-4000-8000-000000000001");
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var delContrato = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega, contratoCateringId: contratoCancelado);
        var deOtro = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var rutaId = await CrearRutaAsync(repartidorId, delContrato, deOtro);
        var json = $$"""{"contratoId":"{{contratoCancelado}}","pacienteId":"{{Guid.Empty}}","tipoServicio":"CATERING","fechaCancelacion":"2025-07-01","motivo":null}""";

        // Act
        var resultado = await ProcesarAsync("contrato.cancelado", "msg-contrato-1", json);

        // Assert
        Assert.Equal(ResultadoProcesamiento.Confirmado, resultado);
        var ruta = await GetAsync<RutaResponse>($"/api/rutas/{rutaId}");
        Assert.Equal("PENDIENTE", ruta.Estado);
        Assert.Equal(new[] { deOtro }, ruta.Paradas.Select(p => p.PaqueteId));
        Assert.Equal("DESCARTADO", await EstadoPaqueteAsync(delContrato));
        Assert.Equal("ASIGNADO", await EstadoPaqueteAsync(deOtro));
    }

    [Fact]
    public async Task CalendarioCancelado_que_vacia_la_ruta_la_cancela_y_el_repartidor_queda_libre()
    {
        // Arrange
        var pacienteId = Guid.Parse("a0000000-0000-4000-8000-000000000002");
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paquete = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega, pacienteId: pacienteId);
        var rutaId = await CrearRutaAsync(repartidorId, paquete);
        var json = $$"""{"calendario_id":"{{Guid.Empty}}","paciente_id":"{{pacienteId}}","fechas_canceladas":["2025-07-10"]}""";

        // Act
        var resultado = await ProcesarAsync("calendario.cancelado", "msg-calendario-1", json);

        // Assert
        Assert.Equal(ResultadoProcesamiento.Confirmado, resultado);
        var ruta = await GetAsync<RutaResponse>($"/api/rutas/{rutaId}");
        Assert.Equal("CANCELADA", ruta.Estado);
        Assert.Empty(ruta.Paradas);
        Assert.Equal("DESCARTADO", await EstadoPaqueteAsync(paquete));
        var otraRuta = await _client.PostAsJsonAsync("/api/rutas", new { Fecha = "2025-07-10", RepartidorId = repartidorId, PaqueteIds = new[] { await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega) } });
        Assert.Equal(HttpStatusCode.OK, otraRuta.StatusCode); // I11: the repartidor was released
    }

    [Fact]
    public async Task ContratoCancelado_con_ruta_en_camino_no_la_toca()
    {
        // Arrange
        var contratoId = Guid.Parse("c0000000-0000-4000-8000-000000000003");
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paquete = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega, contratoCateringId: contratoId);
        var (rutaId, _) = await PrecondicionHelper.CrearYIniciarRutaAsync(_client, repartidorId, paquete, FechaEntrega);
        var json = $$"""{"contratoId":"{{contratoId}}","tipoServicio":"CATERING"}""";

        // Act
        var resultado = await ProcesarAsync("contrato.cancelado", "msg-contrato-3", json);

        // Assert
        Assert.Equal(ResultadoProcesamiento.Confirmado, resultado);
        var ruta = await GetAsync<RutaResponse>($"/api/rutas/{rutaId}");
        Assert.Equal("EN_CAMINO", ruta.Estado);
        Assert.Single(ruta.Paradas);
        Assert.Equal("ASIGNADO", await EstadoPaqueteAsync(paquete));
    }

    private async Task<ResultadoProcesamiento> ProcesarAsync(string routingKey, string messageId, string json)
    {
        var procesador = _factory.Services.GetRequiredService<ProcesadorMensajeIntegracion>();
        return await procesador.ProcesarAsync(routingKey, messageId, json, redelivered: false, CancellationToken.None);
    }

    private async Task<Guid> CrearRutaAsync(Guid repartidorId, params Guid[] paqueteIds)
    {
        var response = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = paqueteIds });
        response.EnsureSuccessStatusCode();
        return await PrecondicionHelper.LeerIdAsync(response, "rutaId");
    }

    private async Task<string> EstadoPaqueteAsync(Guid paqueteId)
    {
        var paquetes = await GetAsync<List<PaqueteResponse>>($"/api/paquetes?fecha={FechaEntrega:yyyy-MM-dd}");
        return paquetes.Single(p => p.PaqueteId == paqueteId).Estado;
    }

    private async Task<T> GetAsync<T>(string url)
    {
        var response = await _client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOpts))!;
    }

    private sealed record RutaResponse(Guid RutaId, string Estado, List<ParadaResponse> Paradas);

    private sealed record ParadaResponse(Guid ParadaId, Guid PaqueteId);

    private sealed record PaqueteResponse(Guid PaqueteId, string Estado);
}
