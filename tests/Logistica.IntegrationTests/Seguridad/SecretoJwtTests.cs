using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Logistica.IntegrationTests.Seguridad;

// S6 (R-8): appsettings.json no trae el secreto del JWT. Sin Jwt:Secret (variable Jwt__Secret,
// del .env) el servicio no arranca: nunca valida tokens con un secreto conocido.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "S6-SecretoJwt")]
public sealed class SecretoJwtTests
{
    private sealed class FabricaSinSecreto : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Production: no carga appsettings.Development.json (el único con un secreto, de desarrollo).
            builder.UseEnvironment("Production");
            builder.UseSetting("RabbitMq:Habilitado", "false");
            builder.UseSetting("ServiceDiscovery:ServiceId", "");
            builder.UseSetting("Database:MigrarAlArrancar", "false");
            builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Database=no_existe;Username=x;Password=x;Timeout=2");
        }
    }

    [Fact]
    public void Sin_Jwt_Secret_el_servicio_no_arranca()
    {
        // Arrange
        using var fabrica = new FabricaSinSecreto();

        // Act
        var error = Record.Exception(() => fabrica.Services);

        // Assert
        Assert.NotNull(error);
        Assert.Contains("Jwt:Secret", error!.ToString());
    }
}
