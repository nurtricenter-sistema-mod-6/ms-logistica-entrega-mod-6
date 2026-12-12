using System.Net.Http.Json;
using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Application.PaquetesRecibidos;
using Logistica.Infrastructure.Persistence;
using Logistica.IntegrationTests.Setup;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Logistica.IntegrationTests.Flujos;

// I9 (RN-17) under concurrency (R-17): CrearRutaCommandHandler checks the POR_ASIGNAR pool and
// then marks the packages. Two routes that read the pool before either commits must not both
// take the same package. The interleaving is reproduced step by step with two scopes (no
// threads), so the test is deterministic.
[Trait("Capa", "Integracion")]
[Trait("Flujo", "F13-ConcurrenciaI9")]
public sealed class ConcurrenciaI9Tests : IClassFixture<LogisticaWebApplicationFactory>
{
    private static readonly DateOnly FechaEntrega = new(2025, 8, 21);

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ConcurrenciaI9Tests(LogisticaWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task MarcarAsignados_dos_operaciones_que_leyeron_el_paquete_a_la_vez_la_segunda_falla_por_concurrencia()
    {
        // Arrange
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        using var scopeA = _factory.Services.CreateScope();
        using var scopeB = _factory.Services.CreateScope();
        var storeA = scopeA.ServiceProvider.GetRequiredService<IPaqueteRecibidoStore>();
        var storeB = scopeB.ServiceProvider.GetRequiredService<IPaqueteRecibidoStore>();
        await storeA.MarcarAsignadosAsync([paqueteId]);
        await storeB.MarcarAsignadosAsync([paqueteId]);
        await scopeA.ServiceProvider.GetRequiredService<LogisticaDbContext>().SaveChangesAsync();

        // Act
        var guardarB = () => scopeB.ServiceProvider.GetRequiredService<LogisticaDbContext>().SaveChangesAsync();

        // Assert
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(guardarB);
    }

    [Fact]
    public async Task MarcarAsignados_paquete_que_otra_ruta_asigno_despues_de_leer_el_pool_lanza_I9_PAQUETE_YA_ASIGNADO()
    {
        // Arrange: route A takes the package; operation B still holds a pool read from before.
        var repartidorId = await PrecondicionHelper.CrearRepartidorAsync(_client);
        var paqueteId = await PrecondicionHelper.CrearPaqueteAsync(_factory, FechaEntrega);
        var crear = await _client.PostAsJsonAsync("/api/rutas",
            new { Fecha = FechaEntrega.ToString("yyyy-MM-dd"), RepartidorId = repartidorId, PaqueteIds = new[] { paqueteId } });
        crear.EnsureSuccessStatusCode();
        using var scopeB = _factory.Services.CreateScope();
        var storeB = scopeB.ServiceProvider.GetRequiredService<IPaqueteRecibidoStore>();

        // Act
        var error = await Assert.ThrowsAsync<DomainException>(() => storeB.MarcarAsignadosAsync([paqueteId]));

        // Assert
        Assert.Equal("I9_PAQUETE_YA_ASIGNADO", error.Error.Code); // I9 (RN-17)
        using var lectura = _factory.Services.CreateScope();
        var paquete = await lectura.ServiceProvider.GetRequiredService<LogisticaDbContext>()
            .PaquetesRecibidos.AsNoTracking().SingleAsync(p => p.PaqueteId == paqueteId);
        Assert.Equal(EstadoAsignacion.ASIGNADO, paquete.Estado);
    }
}
