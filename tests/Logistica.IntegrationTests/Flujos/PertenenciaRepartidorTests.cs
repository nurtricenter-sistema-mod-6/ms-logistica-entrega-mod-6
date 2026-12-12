using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Logistica.IntegrationTests.Flujos;

// S4 (repartidor, R-9): with the repartidor role, a route can only be started, worked on and
// read by the repartidor of the "repartidor_id" claim; without the claim, 403. The admin is not
// filtered. As with evidences (§11.7), ownership is checked before existence.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F14-PertenenciaRepartidor")]
public sealed class PertenenciaRepartidorTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 8, 22);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _admin;

    public PertenenciaRepartidorTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory;
        _admin = factory.CreateClient();
    }

    private HttpClient Repartidor(Guid? repartidorId)
    {
        var cliente = _factory.CreateClient();
        cliente.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenDePrueba.Generar("repartidor", repartidorId: repartidorId));
        return cliente;
    }

    // POST /api/rutas + optimizar: the route stays PENDIENTE, ready to be started.
    private async Task<(Guid repartidorId, Guid rutaId)> RutaOptimizadaAsync()
    {
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_admin);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var crear = await _admin.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });
        crear.EnsureSuccessStatusCode();
        var rutaId = await PrecondicionHelper.LeerIdAsync(crear, "rutaId");
        var optimizar = await _admin.PostAsJsonAsync($"/api/rutas/{rutaId}/optimizar", new
        {
            Calle = "Deposito Central", Zona = "Centro", Ciudad = "Santa Cruz", Referencia = (string?)null,
            Latitud = -17.78m, Longitud = -63.18m
        });
        optimizar.EnsureSuccessStatusCode();
        return (repartidorId, rutaId);
    }

    private async Task<(Guid repartidorId, Guid rutaId, Guid paradaId)> RutaEnCaminoAsync()
    {
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_admin);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var (rutaId, paradaId) = await PrecondicionHelper.CrearYIniciarRutaAsync(_admin, repartidorId, paqueteId, FechaEntrega);
        return (repartidorId, rutaId, paradaId);
    }

    private static MultipartFormDataContent FormConfirmar()
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent("FOTO"), "Tipo" },
            { new StringContent("Ana Pérez"), "ReceptorNombre" },
        };
        var archivo = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        archivo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(archivo, "Archivo", "evidencia.png");
        return form;
    }

    private static async Task AssertAccesoDenegadoAsync(HttpResponseMessage respuesta)
    {
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        var cuerpo = await respuesta.Content.ReadFromJsonAsync<JsonElement>(JsonOpts);
        Assert.Equal("ACCESO_DENEGADO", cuerpo.GetProperty("codigo").GetString());
    }

    private async Task<string?> EstadoRutaAsync(Guid rutaId) =>
        (await _admin.GetFromJsonAsync<JsonElement>($"/api/rutas/{rutaId}", JsonOpts)).GetProperty("estado").GetString();

    [Fact]
    public async Task Iniciar_ruta_de_otro_repartidor_responde_403_ACCESO_DENEGADO_y_la_ruta_sigue_PENDIENTE()
    {
        // Arrange
        var (_, rutaId) = await RutaOptimizadaAsync();
        var otro = await PrecondicionHelper.CrearRepartidorAsync(_admin);

        // Act
        var respuesta = await Repartidor(otro).PostAsync($"/api/rutas/{rutaId}/iniciar", content: null);

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
        Assert.Equal("PENDIENTE", await EstadoRutaAsync(rutaId));
    }

    [Fact]
    public async Task Iniciar_sin_claim_repartidor_id_responde_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (_, rutaId) = await RutaOptimizadaAsync();

        // Act
        var respuesta = await Repartidor(null).PostAsync($"/api/rutas/{rutaId}/iniciar", content: null);

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
        Assert.Equal("PENDIENTE", await EstadoRutaAsync(rutaId));
    }

    [Fact]
    public async Task Iniciar_su_propia_ruta_responde_200_EN_CAMINO()
    {
        // Arrange
        var (repartidorId, rutaId) = await RutaOptimizadaAsync();

        // Act
        var respuesta = await Repartidor(repartidorId).PostAsync($"/api/rutas/{rutaId}/iniciar", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal("EN_CAMINO", await EstadoRutaAsync(rutaId));
    }

    [Fact]
    public async Task Confirmar_parada_de_otro_repartidor_responde_403_ACCESO_DENEGADO_y_la_parada_no_cambia()
    {
        // Arrange
        var (_, rutaId, paradaId) = await RutaEnCaminoAsync();
        var otro = await PrecondicionHelper.CrearRepartidorAsync(_admin);

        // Act
        using var form = FormConfirmar();
        var respuesta = await Repartidor(otro).PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/confirmar", form);

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
        var ruta = await _admin.GetFromJsonAsync<JsonElement>($"/api/rutas/{rutaId}", JsonOpts);
        Assert.Equal("EN_CAMINO", ruta.GetProperty("paradas")[0].GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Reportar_incidencia_en_ruta_de_otro_repartidor_responde_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (_, rutaId, paradaId) = await RutaEnCaminoAsync();
        var otro = await PrecondicionHelper.CrearRepartidorAsync(_admin);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("DIRECCION_NO_ENCONTRADA"), "Motivo" },
            { new StringContent("No se encontró el domicilio"), "Descripcion" },
        };

        // Act
        var respuesta = await Repartidor(otro).PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/incidencia", form);

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
        var ruta = await _admin.GetFromJsonAsync<JsonElement>($"/api/rutas/{rutaId}", JsonOpts);
        Assert.Equal("EN_CAMINO", ruta.GetProperty("paradas")[0].GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Leer_ruta_de_otro_repartidor_responde_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (_, rutaId) = await RutaOptimizadaAsync();
        var otro = await PrecondicionHelper.CrearRepartidorAsync(_admin);

        // Act
        var respuesta = await Repartidor(otro).GetAsync($"/api/rutas/{rutaId}");

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
    }

    [Fact]
    public async Task Leer_su_propia_ruta_responde_200()
    {
        // Arrange
        var (repartidorId, rutaId) = await RutaOptimizadaAsync();

        // Act
        var respuesta = await Repartidor(repartidorId).GetAsync($"/api/rutas/{rutaId}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
    }

    [Fact]
    public async Task Leer_ruta_inexistente_con_rol_repartidor_responde_403_y_no_revela_si_existe()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_admin);

        // Act
        var respuesta = await Repartidor(repartidorId).GetAsync($"/api/rutas/{Guid.NewGuid()}");

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
    }

    [Fact]
    public async Task Leer_la_ruta_del_dia_de_otro_repartidor_responde_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (repartidorId, _) = await RutaOptimizadaAsync();
        var otro = await PrecondicionHelper.CrearRepartidorAsync(_admin);

        // Act
        var respuesta = await Repartidor(otro).GetAsync($"/api/rutas?repartidorId={repartidorId}&fecha={FechaEntrega:yyyy-MM-dd}");

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
    }

    [Fact]
    public async Task Leer_su_ruta_del_dia_responde_200()
    {
        // Arrange
        var (repartidorId, rutaId) = await RutaOptimizadaAsync();

        // Act
        var respuesta = await Repartidor(repartidorId).GetAsync($"/api/rutas?repartidorId={repartidorId}&fecha={FechaEntrega:yyyy-MM-dd}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal(rutaId, (await respuesta.Content.ReadFromJsonAsync<JsonElement>(JsonOpts)).GetProperty("rutaId").GetGuid());
    }

    [Fact]
    public async Task Ver_el_mapa_de_la_ruta_de_otro_repartidor_responde_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (_, rutaId) = await RutaOptimizadaAsync();
        var otro = await PrecondicionHelper.CrearRepartidorAsync(_admin);

        // Act
        var respuesta = await Repartidor(otro).GetAsync($"/api/rutas/{rutaId}/mapa");

        // Assert
        await AssertAccesoDenegadoAsync(respuesta);
    }

    [Fact]
    public async Task El_admin_lee_cualquier_ruta_sin_claim_repartidor_id()
    {
        // Arrange
        var (_, rutaId) = await RutaOptimizadaAsync();

        // Act
        var respuesta = await _admin.GetAsync($"/api/rutas/{rutaId}/mapa");

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
    }
}
