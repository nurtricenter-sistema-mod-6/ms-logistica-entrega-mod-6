using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Logistica.IntegrationTests.Flujos;

// §11.7 DESIGN.md (INC-5, plan de adecuacion S1/T1): delivery evidences are personal data and
// the proof behind a claim (RN-16), so they are served only to authorized users.
// S25 (§14.2.6, §18.3): the evidence is a row of the `evidencias` table, written in the same
// SaveChanges as the constancia or incidencia, and served from there.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F6-Evidencias")]
public sealed class EvidenciasTests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 8, 5);
    private static readonly Guid PacienteDueno = Guid.Parse("b0000000-0000-4000-8000-000000000001");
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly string Sha256Png = Convert.ToHexStringLower(SHA256.HashData(Png));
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
        var (_, url) = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar(rol)).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Confirmar_devuelve_una_url_con_el_id_de_la_evidencia()
    {
        // Act
        var (_, url) = await ConfirmarConEvidenciaAsync();

        // Assert
        Assert.StartsWith("/evidencias/", url);
        Assert.True(Guid.TryParse(url["/evidencias/".Length..], out _));
    }

    [Fact]
    public async Task Confirmar_guarda_la_evidencia_en_la_tabla_con_su_tamano_tipo_y_sha256()
    {
        // Act
        var (paradaId, url) = await ConfirmarConEvidenciaAsync();

        // Assert — the row is read back from the database (IT-05)
        var fila = Assert.Single(await FilasDeEvidenciaAsync(paradaId));
        Assert.Equal(url, $"/evidencias/{fila.Id}");
        Assert.Equal("image/png", fila.ContentType);
        Assert.Equal(Png.Length, fila.TamanoBytes);
        Assert.Equal(Sha256Png, fila.Sha256);
        Assert.Equal(Png, fila.Contenido);
    }

    [Fact]
    public async Task Confirmar_parada_ya_confirmada_devuelve_409_y_no_guarda_otra_evidencia()
    {
        // I4 (RN-16): the rejected second attempt leaves no orphan evidence behind.

        // Arrange
        var (rutaId, paradaId) = await RutaIniciadaAsync();
        (await ConfirmarAsync(rutaId, paradaId)).EnsureSuccessStatusCode();

        // Act
        var segundo = await ConfirmarAsync(rutaId, paradaId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, segundo.StatusCode);
        Assert.Equal("I4_TRANSICION_INVALIDA", await CodigoAsync(segundo));
        Assert.Single(await FilasDeEvidenciaAsync(paradaId));
    }

    [Theory]
    [InlineData(EntityState.Modified)]
    [InlineData(EntityState.Deleted)]
    public async Task SaveChanges_con_una_evidencia_modificada_o_eliminada_lanza_y_la_fila_queda_intacta(EntityState estado)
    {
        // Arrange
        var (paradaId, _) = await ConfirmarConEvidenciaAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        var evidencia = await db.Evidencias.SingleAsync(e => e.ParadaId == paradaId);
        db.Entry(evidencia).State = estado;

        // Act
        var accion = () => db.SaveChangesAsync();

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(accion);
        var fila = Assert.Single(await FilasDeEvidenciaAsync(paradaId));
        Assert.Equal(Sha256Png, fila.Sha256);
    }

    [Fact]
    public async Task Get_evidencia_de_una_incidencia_con_foto_devuelve_200()
    {
        // Arrange
        var (rutaId, paradaId) = await RutaIniciadaAsync();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("PACIENTE_AUSENTE"), "Motivo");
        form.Add(new StringContent("Nadie atendio la puerta"), "Descripcion");
        form.Add(ArchivoPng(), "Archivo", "incidencia.png");
        (await _admin.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/incidencia", form)).EnsureSuccessStatusCode();
        var ruta = await _admin.GetFromJsonAsync<RutaResponse>($"/api/rutas/{rutaId}", JsonOpts);
        var url = ruta!.Paradas.Single(p => p.ParadaId == paradaId).Incidencia!.UrlFoto!;

        // Act
        var response = await _admin.GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Png, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Get_evidencia_devuelve_ETag_sha256_y_Cache_Control_private()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await _admin.GetAsync(url);

        // Assert
        Assert.Equal($"\"{Sha256Png}\"", response.Headers.ETag?.Tag);
        Assert.True(response.Headers.CacheControl?.Private);
    }

    [Fact]
    public async Task Get_evidencia_con_If_None_Match_igual_al_ETag_devuelve_304()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{Sha256Png}\""));

        // Act
        var response = await _admin.SendAsync(request);

        // Assert
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
    }

    [Fact]
    public async Task Get_evidencia_del_propio_paciente_devuelve_200()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente", PacienteDueno)).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Get_evidencia_sin_token_devuelve_401_NO_AUTENTICADO()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();

        var sinToken = _factory.CreateDefaultClient();
        sinToken.DefaultRequestHeaders.Authorization = null; // the factory adds an admin token by default

        // Act
        var response = await sinToken.GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("NO_AUTENTICADO", await CodigoAsync(response));
    }

    [Fact]
    public async Task Get_evidencia_de_otro_paciente_devuelve_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();
        var otroPaciente = Guid.Parse("b0000000-0000-4000-8000-000000000099");

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente", otroPaciente)).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", await CodigoAsync(response)); // S26, T31: one 403 code in every service
    }

    [Fact]
    public async Task Get_evidencia_inexistente_con_token_de_paciente_devuelve_403_ACCESO_DENEGADO()
    {
        // Ownership is checked before existence: a patient cannot probe which evidences exist.

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente", PacienteDueno))
            .GetAsync("/evidencias/c0000000-0000-4000-8000-0000000000ff");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", await CodigoAsync(response)); // S26, T31: one 403 code in every service
    }

    [Fact]
    public async Task Get_evidencia_con_token_de_paciente_sin_paciente_id_devuelve_403()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("paciente")).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", await CodigoAsync(response)); // S26, T31: one 403 code in every service
    }

    [Fact]
    public async Task Get_evidencia_con_rol_sin_acceso_devuelve_403_ACCESO_DENEGADO()
    {
        // Arrange
        var (_, url) = await ConfirmarConEvidenciaAsync();

        // Act
        var response = await ClienteCon(TokenDePrueba.Generar("cocina")).GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", await CodigoAsync(response));
    }

    [Theory]
    [InlineData("no-es-un-guid")]
    [InlineData("b0000000-0000-4000-8000-000000000001-1700000000000.png")] // file name of the disk phase
    [InlineData("..%2Fappsettings.json")]
    public async Task Get_evidencia_con_id_invalido_devuelve_400_ID_INVALIDO(string id)
    {
        // Act
        var response = await _admin.GetAsync($"/evidencias/{id}");

        // Assert: INC-27, a malformed id is the generic D2.1 case, like any other route id (S27)
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var cuerpo = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("ID_INVALIDO", cuerpo.GetProperty("codigo").GetString());
        Assert.Equal("El identificador 'evidenciaId' no tiene un formato válido.", cuerpo.GetProperty("mensaje").GetString());
    }

    [Fact]
    public async Task Get_evidencia_inexistente_devuelve_400_EVIDENCIA_NO_ENCONTRADA()
    {
        // Act
        var response = await _admin.GetAsync("/evidencias/c0000000-0000-4000-8000-0000000000ff");

        // Assert: S27 decision (a), 404 is only for a path that does not exist
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EVIDENCIA_NO_ENCONTRADA", await CodigoAsync(response));
    }

    private HttpClient ClienteCon(string token)
    {
        var client = _factory.CreateDefaultClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<(Guid RutaId, Guid ParadaId)> RutaIniciadaAsync()
    {
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_admin);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega, pacienteId: PacienteDueno);
        return await PrecondicionHelper.CrearYIniciarRutaAsync(_admin, repartidorId, paqueteId, FechaEntrega);
    }

    private async Task<HttpResponseMessage> ConfirmarAsync(Guid rutaId, Guid paradaId)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("FOTO"), "Tipo");
        form.Add(new StringContent("Receptor Prueba"), "ReceptorNombre");
        form.Add(ArchivoPng(), "Archivo", "evidencia.png");
        return await _admin.PostAsync($"/api/rutas/{rutaId}/paradas/{paradaId}/confirmar", form);
    }

    // Confirms a delivery of PacienteDueno and returns the evidence URL stored in its constancia.
    private async Task<(Guid ParadaId, string Url)> ConfirmarConEvidenciaAsync()
    {
        var (rutaId, paradaId) = await RutaIniciadaAsync();
        (await ConfirmarAsync(rutaId, paradaId)).EnsureSuccessStatusCode();

        var ruta = await _admin.GetFromJsonAsync<RutaResponse>($"/api/rutas/{rutaId}", JsonOpts);
        return (paradaId, ruta!.Paradas.Single(p => p.ParadaId == paradaId).Constancia!.UrlEvidencia);
    }

    private static ByteArrayContent ArchivoPng()
    {
        var archivo = new ByteArrayContent(Png);
        archivo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return archivo;
    }

    // Raw SQL on purpose: the test reads the physical table, not the EF model under test.
    private async Task<List<FilaEvidencia>> FilasDeEvidenciaAsync(Guid paradaId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticaDbContext>();
        return await db.Database.SqlQuery<FilaEvidencia>($"""
            SELECT id AS "Id", content_type AS "ContentType", tamano_bytes AS "TamanoBytes",
                   sha256 AS "Sha256", contenido AS "Contenido"
            FROM evidencias WHERE parada_id = {paradaId}
            """).ToListAsync();
    }

    private static async Task<string?> CodigoAsync(HttpResponseMessage response)
    {
        var cuerpo = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(cuerpo) ? null : JsonDocument.Parse(cuerpo).RootElement.GetProperty("codigo").GetString();
    }

    private sealed class FilaEvidencia
    {
        public Guid Id { get; set; }
        public string ContentType { get; set; } = string.Empty;
        public long TamanoBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public byte[] Contenido { get; set; } = [];
    }

    private sealed record RutaResponse(List<ParadaResponse> Paradas);

    private sealed record ParadaResponse(Guid ParadaId, ConstanciaResponse? Constancia, IncidenciaResponse? Incidencia);

    private sealed record ConstanciaResponse(string UrlEvidencia);

    private sealed record IncidenciaResponse(string? UrlFoto);
}
