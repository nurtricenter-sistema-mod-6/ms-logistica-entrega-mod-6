using Logistica.Application.Abstractions;

namespace Logistica.Application.Tests.Abstractions;

// S4 (repartidor): a repartidor only works on its own routes; the admin is not filtered.
[Trait("Capa", "Unit")]
public class AccesoARutaTests
{
    private static readonly Guid Propio = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Ajeno = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Verificar_repartidor_sobre_su_propia_ruta_no_lanza()
    {
        // Arrange
        var acceso = new AccesoARuta(SoloPropias: true, RepartidorIdSolicitante: Propio);

        // Act
        var excepcion = Record.Exception(() => acceso.Verificar(Propio));

        // Assert
        Assert.Null(excepcion);
    }

    [Fact]
    public void Verificar_repartidor_sobre_ruta_ajena_lanza_AccesoDenegado()
    {
        // Arrange
        var acceso = new AccesoARuta(SoloPropias: true, RepartidorIdSolicitante: Propio);

        // Act + Assert
        Assert.Throws<AccesoDenegadoException>(() => acceso.Verificar(Ajeno));
    }

    [Fact]
    public void Verificar_repartidor_sin_claim_lanza_AccesoDenegado()
    {
        // Arrange
        var acceso = new AccesoARuta(SoloPropias: true, RepartidorIdSolicitante: null);

        // Act + Assert
        Assert.Throws<AccesoDenegadoException>(() => acceso.Verificar(Propio));
    }

    [Fact]
    public void Verificar_repartidor_sobre_ruta_inexistente_lanza_AccesoDenegado_antes_que_no_encontrada()
    {
        // Arrange
        var acceso = new AccesoARuta(SoloPropias: true, RepartidorIdSolicitante: Propio);

        // Act + Assert
        Assert.Throws<AccesoDenegadoException>(() => acceso.Verificar(null));
    }

    [Fact]
    public void Verificar_admin_sobre_cualquier_ruta_no_lanza()
    {
        // Arrange
        var acceso = new AccesoARuta(SoloPropias: false, RepartidorIdSolicitante: null);

        // Act
        var excepcion = Record.Exception(() => acceso.Verificar(Ajeno));

        // Assert
        Assert.Null(excepcion);
    }
}
