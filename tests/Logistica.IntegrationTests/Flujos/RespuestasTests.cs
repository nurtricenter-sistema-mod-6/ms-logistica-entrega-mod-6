using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Logistica.IntegrationTests.Flujos;

// S27 (REGLAS-MINIMAS A5, H2): /health answers one JSON body with the database and the broker,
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
        // Arrange: H2 (L50 #13), a static /health would mislead Consul
        using var sinBroker = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RabbitMq:Habilitado", "true");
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
}
