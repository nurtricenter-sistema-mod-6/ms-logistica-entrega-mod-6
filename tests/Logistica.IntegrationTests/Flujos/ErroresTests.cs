using System.Net;
using System.Text;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;

namespace Logistica.IntegrationTests.Flujos;

// §11.9 DESIGN.md (REGLAS-MINIMAS D2, plan de adecuacion S19): malformed client input is a 4xx
// with {codigo, mensaje}, never a 500 and never an empty body.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F7-Errores")]
public sealed class ErroresTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private readonly HttpClient _client;

    public ErroresTests(LogisticaWebApplicationFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task Post_con_json_mal_formado_devuelve_400_SOLICITUD_INVALIDA()
    {
        // Act
        var response = await _client.PostAsync("/api/repartidores",
            new StringContent("{ \"nombre\": ", Encoding.UTF8, "application/json"));

        // Assert
        await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
    }

    [Fact]
    public async Task Get_con_query_de_fecha_invalida_devuelve_400_SOLICITUD_INVALIDA()
    {
        // Act
        var response = await _client.GetAsync("/api/paquetes?fecha=no-es-fecha");

        // Assert
        await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
    }

    [Fact]
    public async Task Post_multipart_con_tipo_de_constancia_desconocido_devuelve_400_SOLICITUD_INVALIDA()
    {
        // Arrange
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("VIDEO"), "Tipo");
        form.Add(new StringContent("Receptor"), "ReceptorNombre");

        // Act
        var response = await _client.PostAsync($"/api/rutas/{Guid.Empty}/paradas/{Guid.Empty}/confirmar", form);

        // Assert
        await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
    }

    [Fact]
    public async Task Get_ruta_con_id_que_no_es_guid_devuelve_400_ID_INVALIDO()
    {
        // Act
        var response = await _client.GetAsync("/api/rutas/no-es-guid");

        // Assert: S27 (T31), 404 is only for a path that does not exist
        await AfirmarAsync(response, HttpStatusCode.BadRequest, "ID_INVALIDO");
    }

    [Fact]
    public async Task Post_accion_de_ruta_con_id_que_no_es_guid_devuelve_400_ID_INVALIDO()
    {
        // Act
        var response = await _client.PostAsync("/api/rutas/no-es-guid/iniciar", null);

        // Assert
        await AfirmarAsync(response, HttpStatusCode.BadRequest, "ID_INVALIDO");
    }

    [Fact]
    public async Task Post_parada_con_id_que_no_es_guid_devuelve_400_ID_INVALIDO()
    {
        // Arrange
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("FIRMA"), "Tipo");
        form.Add(new StringContent("Receptor"), "ReceptorNombre");

        // Act
        var response = await _client.PostAsync($"/api/rutas/{Guid.NewGuid()}/paradas/no-es-guid/confirmar", form);

        // Assert
        await AfirmarAsync(response, HttpStatusCode.BadRequest, "ID_INVALIDO");
    }

    [Fact]
    public async Task Path_inexistente_sigue_devolviendo_404_RECURSO_NO_ENCONTRADO()
    {
        // Act
        var response = await _client.GetAsync("/api/no-existe");

        // Assert
        await AfirmarAsync(response, HttpStatusCode.NotFound, "RECURSO_NO_ENCONTRADO");
    }

    [Fact]
    public async Task Get_ruta_inexistente_devuelve_404_RUTA_NO_ENCONTRADA()
    {
        // Act
        var response = await _client.GetAsync($"/api/rutas/{Guid.Parse("d0000000-0000-4000-8000-000000000001")}");

        // Assert
        await AfirmarAsync(response, HttpStatusCode.NotFound, "RUTA_NO_ENCONTRADA");
    }

    [Fact]
    public async Task Post_con_rol_insuficiente_devuelve_403_ACCESO_DENEGADO()
    {
        // Arrange: a fresh client per test instance, so changing its token affects no other test
        _client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TokenDePrueba.Generar("nutricionista"));

        // Act
        var response = await _client.PostAsync("/api/repartidores",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        // Assert
        await AfirmarAsync(response, HttpStatusCode.Forbidden, "ACCESO_DENEGADO");
    }

    private static async Task AfirmarAsync(HttpResponseMessage response, HttpStatusCode esperado, string codigo)
    {
        Assert.Equal(esperado, response.StatusCode);
        var cuerpo = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(codigo, cuerpo.GetProperty("codigo").GetString());
        Assert.False(string.IsNullOrWhiteSpace(cuerpo.GetProperty("mensaje").GetString()));
    }
}
