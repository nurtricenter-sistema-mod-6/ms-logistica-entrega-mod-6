using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;

namespace Logistica.IntegrationTests.Flujos;

// §11.7 DESIGN.md (INC-5, plan de adecuacion S1/T1): delivery evidences are personal data and
// the proof behind a claim (RN-16), so they are served only to authorized users.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F6-Evidencias")]
public sealed class EvidenciasTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 8, 5);
    private static readonly Guid PacienteDueno = Guid.Parse("b0000000-0000-4000-8000-000000000001");
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly LogisticaWebApplicationFactory _factory;
    private readonly HttpClient _admin;

    public EvidenciasTests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory;
        _admin = factory.CreateClient();
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("repartidor")]
    public async Task Get_evidencia_con_rol_operativo_devuelve_200_y_el_archivo(string rol)
    {
        // Arrange
        var url = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar(rol)).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Get_evidencia_del_propio_paciente_devuelve_200()
    {
        // Arrange
        var url = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente", PacienteDueno)).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Get_evidencia_sin_token_devuelve_401_NO_AUTENTICADO()
    {
        // Arrange
        var url = await ConfirmarConEvidenciaAsync();

        var sinToken = _factory.CreateDefaultClient();
        sinToken.DefaultRequestHeaders.Authorization = null; // the factory adds an admin token by default

        // Act
        var response = await sinToken.GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("NO_AUTENTICADO", await CodigoAsync(response));
    }

    [Fact]
    public async Task Get_evidencia_de_otro_paciente_devuelve_403_EVIDENCIA_ACCESO_DENEGADO()
    {
        // Arrange
        var url = await ConfirmarConEvidenciaAsync();
        var otroPaciente = Guid.Parse("b0000000-0000-4000-8000-000000000099");

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente", otroPaciente)).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("EVIDENCIA_ACCESO_DENEGADO", await CodigoAsync(response));
    }

    [Fact]
    public async Task Get_evidencia_con_token_de_paciente_sin_paciente_id_devuelve_403()
    {
        // Arrange
        var url = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente")).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("EVIDENCIA_ACCESO_DENEGADO", await CodigoAsync(response));
    }

    [Fact]
    public async Task Get_evidencia_con_rol_sin_acceso_devuelve_403_ACCESO_DENEGADO()
    {
        // Arrange
        var url = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("cocina")).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", await CodigoAsync(response));
    }

    [Theory]
    [InlineData("no-es-un-guid-123.png")]
    [InlineData("b0000000-0000-4000-8000-000000000001-123.exe")]
    [InlineData("..%2Fappsettings.json")]
    public async Task Get_evidencia_con_nombre_invalido_devuelve_400_EVIDENCIA_NOMBRE_INVALIDO(string archivo)
    {
        // Act
        var response = await _admin.GetAsync($"/evidencias/{archivo}");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EVIDENCIA_NOMBRE_INVALIDO", await CodigoAsync(response));
    }

    [Fact]
    public async Task Get_evidencia_inexistente_devuelve_404_EVIDENCIA_NO_ENCONTRADA()
    {
        // Act
        var response = await _admin.GetAsync("/evidencias/b0000000-0000-4000-8000-0000000000ff-1700000000000.png");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("EVIDENCIA_NO_ENCONTRADA", await CodigoAsync(response));
    }

    private HttpClient ClienteCon(string token)
    {
        var client = _factory.CreateDefaultClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // Confirms a delivery of PacienteDueno and returns the evidence URL stored in its constancia.
    private async Task<string> ConfirmarConEvidenciaAsync()
    {
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_admin);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega, pacienteId: PacienteDueno);
        var (rutaId, paradaId) = await PrecondicionHelper.CrearYIniciarRutaAsync(_admin, repartidorId, paqueteId, FechaEntrega);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("FOTO"), "Tipo");
        form.Add(new StringContent("Receptor Prueba"), "ReceptorNombre");
        var archivo = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        archivo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(archivo, "Archivo", "evidencia.png");
        (await _admin.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/confirmar", form)).EnsureSuccessStatusCode();

        var ruta = await _admin.GetFromJsonAsync<RutaResponse>($"/api/rutas/{rutaId}", JsonOpts);
        return ruta!.Paradas.Single(p => p.ParadaId == paradaId).Constancia!.UrlEvidencia;
    }

    private static async Task<string?> CodigoAsync(HttpResponseMessage response)
    {
        var cuerpo = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(cuerpo) ? null : JsonDocument.Parse(cuerpo).RootElement.GetProperty("codigo").GetString();
    }

    private sealed record RutaResponse(List<ParadaResponse> Paradas);

    private sealed record ParadaResponse(Guid ParadaId, ConstanciaResponse? Constancia);

    private sealed record ConstanciaResponse(string UrlEvidencia);
}
