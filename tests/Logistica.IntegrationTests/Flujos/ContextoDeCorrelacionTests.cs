using Logistica.Infrastructure.Correlacion;

namespace Logistica.IntegrationTests.Flujos;

// H3: the ambient correlation id (AsyncLocal) and its validation.
[Trait("Capa", "Unit")]
[Trait("Flujo", "F15-Correlacion")]
public sealed class ContextoDeCorrelacionTests
{
    [Fact]
    public void Establecer_al_liberarse_restaura_el_valor_anterior()
    {
        // Arrange
        using var exterior = ContextoDeCorrelacion.Establecer("exterior");

        // Act
        using (ContextoDeCorrelacion.Establecer("interior"))
            Assert.Equal("interior", ContextoDeCorrelacion.Actual);

        // Assert
        Assert.Equal("exterior", ContextoDeCorrelacion.Actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("con espacios")]
    [InlineData("ñandú")]
    public void ValidoONuevo_con_un_valor_invalido_genera_un_id_nuevo_de_32_hex(string? valor)
    {
        // Act
        var id = ContextoDeCorrelacion.ValidoONuevo(valor);

        // Assert
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public void ValidoONuevo_con_mas_de_64_caracteres_genera_un_id_nuevo()
    {
        // Act
        var id = ContextoDeCorrelacion.ValidoONuevo(new string('a', 65));

        // Assert
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public void ValidoONuevo_con_un_valor_valido_lo_conserva()
    {
        // Act
        var id = ContextoDeCorrelacion.ValidoONuevo("req-1.A_b");

        // Assert
        Assert.Equal("req-1.A_b", id);
    }
}
