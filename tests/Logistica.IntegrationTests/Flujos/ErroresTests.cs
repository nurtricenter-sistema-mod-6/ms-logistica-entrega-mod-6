using System.Net;
using System.Text;
using System.Text.Json;
using Logistica.IntegrationTests.Setup;

namespace Logistica.IntegrationTests.Flujos;

// §11.9 DESIGN.md (D2): malformed client input is a 4xx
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

		// Assert: D2.1, 404 is only for a path that does not exist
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
	public async Task Post_confirmar_sin_tipo_de_constancia_devuelve_400_SOLICITUD_INVALIDA()
	{
		// Arrange: S6964, an omitted enum must not default to the first value (FOTO)
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent("Receptor"), "ReceptorNombre");

		// Act
		var response = await _client.PostAsync($"/api/rutas/{Guid.Empty}/paradas/{Guid.Empty}/confirmar", form);

		// Assert
		await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
	}

	[Fact]
	public async Task Post_incidencia_sin_motivo_devuelve_400_SOLICITUD_INVALIDA()
	{
		// Arrange: S6964, an omitted enum must not default to the first value (PACIENTE_AUSENTE)
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent("Nadie abrió"), "Descripcion");

		// Act
		var response = await _client.PostAsync($"/api/rutas/{Guid.Empty}/paradas/{Guid.Empty}/incidencia", form);

		// Assert
		await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
	}

	[Fact]
	public async Task Post_repartidor_sin_capacidad_devuelve_400_SOLICITUD_INVALIDA()
	{
		// Arrange: S6964, an omitted number must not default to 0
		const string cuerpo = """{"nombre":"Ana","telefono":"70000000","tipoVehiculo":"MOTO","placa":"1234ABC"}""";

		// Act
		var response = await _client.PostAsync("/api/repartidores",
			new StringContent(cuerpo, Encoding.UTF8, "application/json"));

		// Assert
		await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
	}

	[Fact]
	public async Task Post_ruta_sin_repartidor_devuelve_400_SOLICITUD_INVALIDA()
	{
		// Arrange: S6964, an omitted Guid must not default to Guid.Empty
		const string cuerpo = """{"fecha":"2026-01-15","paqueteIds":[]}""";

		// Act
		var response = await _client.PostAsync("/api/rutas",
			new StringContent(cuerpo, Encoding.UTF8, "application/json"));

		// Assert
		await AfirmarAsync(response, HttpStatusCode.BadRequest, "SOLICITUD_INVALIDA");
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
	public async Task Get_ruta_inexistente_devuelve_400_RUTA_NO_ENCONTRADA()
	{
		// Act
		var response = await _client.GetAsync($"/api/rutas/{Guid.Parse("d0000000-0000-4000-8000-000000000001")}");

		// Assert: D2.1, a well-formed id that does not exist is 400 with the entity code
		await AfirmarAsync(response, HttpStatusCode.BadRequest, "RUTA_NO_ENCONTRADA");
	}

	[Fact]
	public async Task Post_con_tipo_de_contenido_no_soportado_devuelve_415_TIPO_DE_CONTENIDO_NO_SOPORTADO()
	{
		// Act
		var response = await _client.PostAsync("/api/repartidores",
			new StringContent("nombre=Ana", Encoding.UTF8, "text/plain"));

		// Assert
		await AfirmarAsync(response, HttpStatusCode.UnsupportedMediaType, "TIPO_DE_CONTENIDO_NO_SOPORTADO",
			"El tipo de contenido de la solicitud no está soportado.");
	}

	[Fact]
	public async Task Get_sin_token_devuelve_401_NO_AUTENTICADO_con_el_mensaje_comun()
	{
		// Arrange
		_client.DefaultRequestHeaders.Authorization = null;

		// Act
		var response = await _client.GetAsync("/api/repartidores");

		// Assert
		await AfirmarAsync(response, HttpStatusCode.Unauthorized, "NO_AUTENTICADO",
			"Se requiere un token válido emitido por el API Gateway.");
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
		await AfirmarAsync(response, HttpStatusCode.Forbidden, "ACCESO_DENEGADO",
			"No tiene permiso para realizar esta operación.");
	}

	[Fact]
	public async Task Get_con_token_de_varios_roles_devuelve_403_aunque_uno_sea_admin()
	{
		// Arrange: S8, a token with more than one rol keeps none,
		// the same as the gateway
		_client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
			"Bearer", TokenDePrueba.GenerarConRoles(["paciente", "admin"]));

		// Act
		var response = await _client.GetAsync("/api/repartidores");

		// Assert
		await AfirmarAsync(response, HttpStatusCode.Forbidden, "ACCESO_DENEGADO");
	}

	[Fact]
	public async Task Get_health_sin_token_sigue_respondiendo_200()
	{
		// Arrange: S8, /health is the only anonymous endpoint (pins it under the FallbackPolicy)
		_client.DefaultRequestHeaders.Authorization = null;

		// Act
		var response = await _client.GetAsync("/health");

		// Assert
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	private static async Task AfirmarAsync(HttpResponseMessage response, HttpStatusCode esperado, string codigo,
		string? mensaje = null)
	{
		Assert.Equal(esperado, response.StatusCode);
		var cuerpo = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
		Assert.Equal(codigo, cuerpo.GetProperty("codigo").GetString());
		if (mensaje is null)
			Assert.False(string.IsNullOrWhiteSpace(cuerpo.GetProperty("mensaje").GetString()));
		else
			Assert.Equal(mensaje, cuerpo.GetProperty("mensaje").GetString());
	}
}
