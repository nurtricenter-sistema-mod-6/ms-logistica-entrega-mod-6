using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Logistica.IntegrationTests.Seguridad;

// S6 (R-8): appsettings.json no trae las credenciales de RabbitMQ. Sin RabbitMq:UserName o
// RabbitMq:Password (variables RabbitMq__UserName / RabbitMq__Password, del .env) y con el broker
// habilitado el servicio no arranca: nunca se conecta con un usuario conocido como guest.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "S6-CredencialesRabbitMq")]
public sealed class CredencialesRabbitMqTests
{
    private sealed class FabricaConCredenciales(string? usuario, string? password) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Production: no carga appsettings.Development.json (el único con credenciales, de desarrollo).
            builder.UseEnvironment("Production");
            builder.UseSetting("Jwt:Secret", "secreto-de-pruebas-de-al-menos-32-bytes-0123456789");
            builder.UseSetting("RabbitMq:Habilitado", "true");
            if (usuario is not null)
                builder.UseSetting("RabbitMq:UserName", usuario);
            if (password is not null)
                builder.UseSetting("RabbitMq:Password", password);
            builder.UseSetting("ServiceDiscovery:ServiceId", "");
            builder.UseSetting("Database:MigrarAlArrancar", "false");
            builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Database=no_existe;Username=x;Password=x;Timeout=2");
        }
    }

    [Theory]
    [InlineData(null, "clave-de-prueba", "RabbitMq:UserName")]
    [InlineData("usuario-de-prueba", null, "RabbitMq:Password")]
    [InlineData("", "clave-de-prueba", "RabbitMq:UserName")]
    public void Sin_credenciales_de_RabbitMq_el_servicio_no_arranca(string? usuario, string? password, string faltante)
    {
        // Arrange
        using var fabrica = new FabricaConCredenciales(usuario, password);

        // Act
        var error = Record.Exception(() => fabrica.Services);

        // Assert
        Assert.NotNull(error);
        Assert.Contains(faltante, error!.ToString());
    }
}
