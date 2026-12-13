using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Logistica.IntegrationTests.Flujos;

// A5, H2: /health answers one JSON body with the database and the broker,
// the same as every other service.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F9-Respuestas")]
public sealed class RespuestasTests(LogisticaWebApplicationFactory factory) : IClassFixture<LogisticaWebApplicationFactory>
{
    [Fact]
    public async Task Health_es_anonimo_y_devuelve_json_con_la_base_y_el_broker()
    {
        // Arrange
        var anonimo = factory.CreateClient();
        anonimo.DefaultRequestHeaders.Authorization = null;

        // Act
        var respuesta = await anonimo.GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal("application/json", respuesta.Content.Headers.ContentType?.MediaType);
        var salud = await respuesta.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DISPONIBLE", salud.GetProperty("estado").GetString());
        var componentes = salud.GetProperty("componentes").EnumerateArray()
            .ToDictionary(c => c.GetProperty("nombre").GetString()!, c => c.GetProperty("estado").GetString());
        Assert.Equal(new Dictionary<string, string?> { ["baseDeDatos"] = "DISPONIBLE", ["broker"] = "DISPONIBLE" }, componentes);
    }

    [Fact]
    public async Task Health_con_el_broker_caido_devuelve_503_con_el_componente_no_disponible()
    {
        // Arrange: H2, a static /health would mislead Consul
        using var sinBroker = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RabbitMq:Habilitado", "true");
            builder.UseSetting("RabbitMq:UserName", "usuario-de-prueba");
            builder.UseSetting("RabbitMq:Password", "clave-de-prueba");
            builder.UseSetting("RabbitMq:HostName", "127.0.0.1");
            builder.UseSetting("RabbitMq:Port", "1");
            builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });

        // Act
        var respuesta = await sinBroker.CreateClient().GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
        var salud = await respuesta.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NO_DISPONIBLE", salud.GetProperty("estado").GetString());
        var broker = salud.GetProperty("componentes").EnumerateArray()
            .Single(c => c.GetProperty("nombre").GetString() == "broker");
        Assert.Equal("NO_DISPONIBLE", broker.GetProperty("estado").GetString());
    }

    // ---------------------------------------------------------------------------
    // A5: a create or a command answers 200 with the resource as its GET
    // returns it, never a bare id or an empty body.
    // ---------------------------------------------------------------------------

    private static readonly DateOnly FechaEntrega = new(2026, 6, 15);

    [Fact]
    public async Task Registrar_repartidor_devuelve_200_con_el_repartidor()
    {
        // Arrange
        var client = factory.CreateClient();
        var body = new { Nombre = "Repartidor Respuesta", Telefono = "70100009", TipoVehiculo = "MOTO", Placa = "RSP-001", CapacidadPaquetes = 5 };

        // Act
        var respuesta = await client.PostAsJsonAsync("/api/repartidores", body);

        // Assert
        var repartidor = await AfirmarOkAsync(respuesta);
        Assert.NotEqual(Guid.Empty, repartidor.GetProperty("repartidorId").GetGuid());
        Assert.Equal("Repartidor Respuesta", repartidor.GetProperty("nombre").GetString());
        Assert.True(repartidor.GetProperty("disponible").GetBoolean());
    }

    [Fact]
    public async Task Crear_optimizar_e_iniciar_ruta_devuelven_200_con_la_ruta()
    {
        // Arrange
        var client = factory.CreateClient();
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(factory, FechaEntrega);

        // Act
        var creada = await AfirmarOkAsync(await client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } }));
        var rutaId = creada.GetProperty("rutaId").GetGuid();
        var optimizada = await AfirmarOkAsync(await client.PostAsJsonAsync($"/api/rutas/{rutaId}/optimizar", OrigenDeposito));
        var iniciada = await AfirmarOkAsync(await client.PostAsync($"/api/rutas/{rutaId}/iniciar", null));

        // Assert
        Assert.Equal("PENDIENTE", creada.GetProperty("estado").GetString());
        Assert.Equal(repartidorId, creada.GetProperty("repartidorId").GetGuid());
        Assert.Equal(rutaId, optimizada.GetProperty("rutaId").GetGuid());
        Assert.True(optimizada.GetProperty("optimizada").GetBoolean());
        Assert.Equal(rutaId, iniciada.GetProperty("rutaId").GetGuid());
        Assert.Equal("EN_CAMINO", iniciada.GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Confirmar_parada_y_completar_ruta_devuelven_200_con_la_ruta()
    {
        // Arrange
        var client = factory.CreateClient();
        var (rutaId, paradaId) = await RutaEnCaminoAsync(client);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("FOTO"), "Tipo");
        form.Add(new StringContent("Receptor Respuesta"), "ReceptorNombre");
        var archivo = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        archivo.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(archivo, "Archivo", "evidencia.png");

        // Act
        var confirmada = await AfirmarOkAsync(await client.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/confirmar", form));
        var completada = await AfirmarOkAsync(await client.PostAsync($"/api/rutas/{rutaId}/completar", null));

        // Assert
        Assert.Equal(rutaId, confirmada.GetProperty("rutaId").GetGuid());
        var parada = confirmada.GetProperty("paradas").EnumerateArray().Single(p => p.GetProperty("paradaId").GetGuid() == paradaId);
        Assert.Equal("ENTREGADO", parada.GetProperty("estado").GetString());
        Assert.Equal("COMPLETADA", completada.GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Reportar_incidencia_devuelve_200_con_la_ruta()
    {
        // Arrange
        var client = factory.CreateClient();
        var (rutaId, paradaId) = await RutaEnCaminoAsync(client);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("PACIENTE_AUSENTE"), "Motivo");
        form.Add(new StringContent("No estaba en casa"), "Descripcion");

        // Act
        var respuesta = await client.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/incidencia", form);

        // Assert
        var ruta = await AfirmarOkAsync(respuesta);
        var parada = ruta.GetProperty("paradas").EnumerateArray().Single(p => p.GetProperty("paradaId").GetGuid() == paradaId);
        Assert.Equal("NO_ENTREGADO", parada.GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Cancelar_ruta_devuelve_200_con_la_ruta_cancelada()
    {
        // Arrange
        var client = factory.CreateClient();
        var (rutaId, _) = await RutaEnCaminoAsync(client);

        // Act
        var respuesta = await client.PostAsJsonAsync($"/api/rutas/{rutaId}/cancelar", new { Motivo = "Vehiculo averiado" });

        // Assert
        var ruta = await AfirmarOkAsync(respuesta);
        Assert.Equal(rutaId, ruta.GetProperty("rutaId").GetGuid());
        Assert.Equal("CANCELADA", ruta.GetProperty("estado").GetString());
    }

    private static readonly object OrigenDeposito = new
    {
        Calle = "Deposito Central", Zona = "Centro", Ciudad = "Santa Cruz", Referencia = (string?)null,
        Latitud = -17.78m, Longitud = -63.18m
    };

    private async Task<(Guid RutaId, Guid ParadaId)> RutaEnCaminoAsync(HttpClient client)
    {
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(factory, FechaEntrega);
        return await PrecondicionHelper.CrearYIniciarRutaAsync(client, repartidorId, paqueteId, FechaEntrega);
    }

    private static async Task<JsonElement> AfirmarOkAsync(HttpResponseMessage respuesta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == HttpStatusCode.OK, $"{(int)respuesta.StatusCode}: {texto}");
        Assert.Equal("application/json", respuesta.Content.Headers.ContentType?.MediaType);
        var cuerpo = JsonDocument.Parse(texto).RootElement.Clone();
        Assert.Equal(JsonValueKind.Object, cuerpo.ValueKind);
        return cuerpo;
    }
}
