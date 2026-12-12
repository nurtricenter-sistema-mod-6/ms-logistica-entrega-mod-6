using System.Net.Http.Json;
using System.Text.Json;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Logistica.IntegrationTests.Flujos;

// §14.4 DESIGN.md: an operation is one transaction, so it calls SaveChanges once, from the
// UnitOfWork. When PaqueteRecibidoStore saved on its own, whether a route, its repartidor and its
// packages landed together depended on the order MediatR ran the RutaCancelada policies.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F11-UnaTransaccionPorOperacion")]
public sealed class UnaTransaccionPorOperacionTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 8, 20);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly RegistroDeGuardados _guardados = new();

    public UnaTransaccionPorOperacionTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<LogisticaDbContext>(options => options.AddInterceptors(_guardados))));
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task Crear_una_ruta_escribe_la_ruta_el_repartidor_y_los_paquetes_en_un_solo_SaveChanges()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        _guardados.Reiniciar();

        // Act
        var respuesta = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });

        // Assert
        respuesta.EnsureSuccessStatusCode();
        Assert.Single(_guardados.FilasPorGuardado); // one SaveChanges: the UnitOfWork's
        Assert.Equal("ASIGNADO", await EstadoPaqueteAsync(paqueteId));
    }

    [Fact]
    public async Task Cancelar_una_ruta_escribe_la_ruta_el_repartidor_y_los_paquetes_en_un_solo_SaveChanges()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var crear = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });
        crear.EnsureSuccessStatusCode();
        var rutaId = await PrecondicionHelper.LeerIdAsync(crear, "rutaId");
        _guardados.Reiniciar();

        // Act
        var respuesta = await _client.PostAsJsonAsync($"/api/rutas/{rutaId}/cancelar", new { Motivo = "Prueba de atomicidad" });

        // Assert
        respuesta.EnsureSuccessStatusCode();
        Assert.Single(_guardados.FilasPorGuardado); // one SaveChanges: the UnitOfWork's
        Assert.Equal("CANCELADA", (await GetAsync<JsonElement>($"/api/rutas/{rutaId}")).GetProperty("estado").GetString());
        Assert.Equal("POR_ASIGNAR", await EstadoPaqueteAsync(paqueteId));
        var libres = await GetAsync<List<JsonElement>>("/api/repartidores?disponibles=true");
        Assert.Contains(libres, r => r.GetProperty("repartidorId").GetGuid() == repartidorId);
    }

    [Fact]
    public async Task Cancelar_una_ruta_ya_cancelada_devuelve_409_I13_y_no_guarda_nada()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var crear = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });
        crear.EnsureSuccessStatusCode();
        var rutaId = await PrecondicionHelper.LeerIdAsync(crear, "rutaId");
        (await _client.PostAsJsonAsync($"/api/rutas/{rutaId}/cancelar", new { Motivo = "Primera cancelacion" })).EnsureSuccessStatusCode();
        _guardados.Reiniciar();

        // Act
        var respuesta = await _client.PostAsJsonAsync($"/api/rutas/{rutaId}/cancelar", new { Motivo = "Segunda cancelacion" });

        // Assert
        Assert.Equal(System.Net.HttpStatusCode.Conflict, respuesta.StatusCode);
        Assert.Equal("I13_RUTA_NO_CANCELABLE", (await respuesta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString());
        Assert.Empty(_guardados.FilasPorGuardado);
        Assert.Equal("CANCELADA", (await GetAsync<JsonElement>($"/api/rutas/{rutaId}")).GetProperty("estado").GetString());
        Assert.Equal("POR_ASIGNAR", await EstadoPaqueteAsync(paqueteId));
    }

    private async Task<string> EstadoPaqueteAsync(Guid paqueteId)
    {
        var paquetes = await GetAsync<List<JsonElement>>($"/api/paquetes?fecha={FechaEntrega:yyyy-MM-dd}");
        return paquetes.Single(p => p.GetProperty("paqueteId").GetGuid() == paqueteId).GetProperty("estado").GetString()!;
    }

    private async Task<T> GetAsync<T>(string url)
    {
        var response = await _client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonOpts))!;
    }
}
