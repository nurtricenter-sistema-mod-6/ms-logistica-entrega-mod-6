using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Logistica.IntegrationTests.Flujos;

// §14.2.5 DESIGN.md (plan de adecuacion S23): what is created or modified carries its creation
// and modification dates, stored as an instant and returned in Bolivia time (UTC-4).
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F8-Auditoria")]
public sealed class AuditoriaTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 9, 1);
    private static readonly DateTimeOffset Creacion = new(2025, 8, 31, 13, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Modificacion = new(2025, 8, 31, 15, 30, 0, TimeSpan.Zero);
    private static readonly TimeSpan Bolivia = TimeSpan.FromHours(-4);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly RelojFijo _reloj = new(Creacion);
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public AuditoriaTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(_reloj);
        }));
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task Crear_y_modificar_un_repartidor_registra_ambas_fechas_en_hora_de_Bolivia()
    {
        // Arrange
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        _reloj.Ahora = Modificacion;

        // Act: creating the route marks the repartidor as busy (an update)
        var crear = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });
        crear.EnsureSuccessStatusCode();

        // Assert
        var repartidores = await _client.GetFromJsonAsync<List<ConFechas>>("/api/repartidores", JsonOpts);
        var repartidor = repartidores!.Single(r => r.RepartidorId == repartidorId);
        Assert.Equal(Creacion.ToOffset(Bolivia), repartidor.FechaCreacion);
        Assert.Equal(Bolivia, repartidor.FechaCreacion.Offset);
        Assert.Equal(Modificacion.ToOffset(Bolivia), repartidor.FechaModificacion);
    }

    [Fact]
    public async Task Ruta_paradas_y_paquetes_devuelven_sus_fechas_de_auditoria()
    {
        // Arrange
        _reloj.Ahora = Creacion;
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);

        // Act
        var crear = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });
        var rutaId = await PrecondicionHelper.LeerIdAsync(crear, "rutaId");

        // Assert
        var ruta = await _client.GetFromJsonAsync<RutaConFechas>($"/api/rutas/{rutaId}", JsonOpts);
        Assert.Equal(Creacion.ToOffset(Bolivia), ruta!.FechaCreacion);
        Assert.Equal(Creacion.ToOffset(Bolivia), ruta.FechaModificacion);
        Assert.Equal(Creacion.ToOffset(Bolivia), Assert.Single(ruta.Paradas).FechaCreacion);
        var paquetes = await _client.GetFromJsonAsync<List<PaqueteConFechas>>($"/api/paquetes?fecha={FechaEntrega:yyyy-MM-dd}", JsonOpts);
        var paquete = paquetes!.Single(p => p.PaqueteId == paqueteId);
        Assert.Equal(Creacion.ToOffset(Bolivia), paquete.FechaCreacion);
        Assert.Equal(Creacion.ToOffset(Bolivia), paquete.FechaModificacion);
    }

    [Fact]
    public async Task Confirmar_una_entrega_devuelve_la_hora_de_la_constancia_en_hora_de_Bolivia()
    {
        // Arrange — INC-9 (option C): stamped with the injected clock, returned at UTC-4 like the audit dates
        _reloj.Ahora = Creacion;
        var (rutaId, paradaId) = await RutaEnCaminoAsync();
        using var form = new MultipartFormDataContent
        {
            { new StringContent("FOTO"), "Tipo" },
            { new StringContent("Receptor Prueba"), "ReceptorNombre" },
            { ArchivoPng(), "Archivo", "evidencia.png" }
        };

        // Act
        var respuesta = await _client.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/confirmar", form);
        respuesta.EnsureSuccessStatusCode();

        // Assert
        var ruta = await _client.GetFromJsonAsync<RutaConConstancias>($"/api/rutas/{rutaId}", JsonOpts);
        var constancia = Assert.Single(ruta!.Paradas).Constancia!;
        Assert.Equal(Creacion.ToOffset(Bolivia), constancia.FechaHora);
        Assert.Equal(Bolivia, constancia.FechaHora.Offset);
    }

    [Fact]
    public async Task Reportar_una_incidencia_devuelve_su_hora_en_hora_de_Bolivia()
    {
        // Arrange — INC-9 (option C)
        _reloj.Ahora = Creacion;
        var (rutaId, paradaId) = await RutaEnCaminoAsync();
        using var form = new MultipartFormDataContent
        {
            { new StringContent("PACIENTE_AUSENTE"), "Motivo" },
            { new StringContent("No abrio la puerta"), "Descripcion" }
        };

        // Act
        var respuesta = await _client.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/incidencia", form);
        respuesta.EnsureSuccessStatusCode();

        // Assert
        var ruta = await _client.GetFromJsonAsync<RutaConConstancias>($"/api/rutas/{rutaId}", JsonOpts);
        var incidencia = Assert.Single(ruta!.Paradas).Incidencia!;
        Assert.Equal(Creacion.ToOffset(Bolivia), incidencia.FechaHora);
        Assert.Equal(Bolivia, incidencia.FechaHora.Offset);
    }

    private async Task<(Guid rutaId, Guid paradaId)> RutaEnCaminoAsync()
    {
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        return await PrecondicionHelper.CrearYIniciarRutaAsync(_client, repartidorId, paqueteId, FechaEntrega);
    }

    private static ByteArrayContent ArchivoPng()
    {
        var contenido = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }); // PNG signature
        contenido.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return contenido;
    }

    private sealed class RelojFijo(DateTimeOffset ahora) : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = ahora;

        public override DateTimeOffset GetUtcNow() => Ahora;
    }

    private sealed record ConFechas(Guid RepartidorId, DateTimeOffset FechaCreacion, DateTimeOffset FechaModificacion);

    private sealed record ParadaConFechas(Guid ParadaId, DateTimeOffset FechaCreacion, DateTimeOffset FechaModificacion);

    private sealed record RutaConFechas(Guid RutaId, DateTimeOffset FechaCreacion, DateTimeOffset FechaModificacion, List<ParadaConFechas> Paradas);

    private sealed record FechaHoraDto(DateTimeOffset FechaHora);

    private sealed record ParadaConConstancia(Guid ParadaId, FechaHoraDto? Constancia, FechaHoraDto? Incidencia);

    private sealed record RutaConConstancias(Guid RutaId, List<ParadaConConstancia> Paradas);

    private sealed record PaqueteConFechas(Guid PaqueteId, DateTimeOffset FechaCreacion, DateTimeOffset FechaModificacion);
}
