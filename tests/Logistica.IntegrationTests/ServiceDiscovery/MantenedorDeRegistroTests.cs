using System.Collections.Concurrent;
using Consul;
using Microsoft.Extensions.Logging.Abstractions;
using Logistica.WebApi.ServiceDiscovery;

namespace Logistica.IntegrationTests.ServiceDiscovery;

// R-1: Consul en modo -dev pierde los registros al reiniciarse; la instancia lo comprueba
// periódicamente y se vuelve a registrar, sin rendirse si Consul tarda en volver.
[Trait("Capa", "Integracion")]
public sealed class MantenedorDeRegistroTests
{
    private static readonly AgentServiceRegistration Registro = new() { ID = "servicio-host", Name = "servicio" };

    private static (MantenedorDeRegistro Mantenedor, AgenteFalso Agente) Crear()
    {
        var agente = new AgenteFalso();
        return (new MantenedorDeRegistro(agente, TimeSpan.FromMilliseconds(10), NullLogger.Instance), agente);
    }

    private static async Task<bool> EsperarAsync(Func<bool> condicion, TimeSpan limite)
    {
        var fin = DateTime.UtcNow + limite;
        while (DateTime.UtcNow < fin)
        {
            if (condicion())
                return true;
            await Task.Delay(10);
        }
        return condicion();
    }

    [Fact]
    public async Task Si_Consul_pierde_el_registro_la_instancia_se_vuelve_a_registrar()
    {
        // Arrange
        var (mantenedor, agente) = Crear();
        using var cts = new CancellationTokenSource();
        var tarea = mantenedor.MantenerAsync(Registro, cts.Token);
        Assert.True(await EsperarAsync(() => agente.Registros == 1, TimeSpan.FromSeconds(3)));

        // Act: Consul se reinicia y olvida el registro.
        agente.Registrados.Clear();

        // Assert
        Assert.True(await EsperarAsync(() => agente.Registros == 2, TimeSpan.FromSeconds(3)));
        cts.Cancel();
        await tarea;
    }

    [Fact]
    public async Task Si_el_registro_sigue_vigente_no_se_vuelve_a_registrar()
    {
        // Arrange
        var (mantenedor, agente) = Crear();
        using var cts = new CancellationTokenSource();

        // Act
        var tarea = mantenedor.MantenerAsync(Registro, cts.Token);
        await Task.Delay(300);
        cts.Cancel();
        await tarea;

        // Assert
        Assert.Equal(1, agente.Registros);
        Assert.True(agente.Consultas > 1);
    }

    [Fact]
    public async Task Consul_caido_mas_de_30_intentos_no_detiene_el_registro()
    {
        // Arrange
        var (mantenedor, agente) = Crear();
        agente.FallosPendientes = 40;
        using var cts = new CancellationTokenSource();

        // Act
        var tarea = mantenedor.MantenerAsync(Registro, cts.Token);

        // Assert
        Assert.True(await EsperarAsync(() => agente.Registros == 1, TimeSpan.FromSeconds(5)));
        cts.Cancel();
        await tarea;
    }

    private sealed class AgenteFalso : IAgenteConsul
    {
        private int _registros;
        private int _consultas;

        public ConcurrentDictionary<string, bool> Registrados { get; } = new();
        public int FallosPendientes;
        public int Registros => Volatile.Read(ref _registros);
        public int Consultas => Volatile.Read(ref _consultas);

        public Task<bool> EstaRegistradoAsync(string id, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _consultas);
            if (Interlocked.Decrement(ref FallosPendientes) >= 0)
                throw new HttpRequestException("Consul no responde");
            return Task.FromResult(Registrados.ContainsKey(id));
        }

        public Task RegistrarAsync(AgentServiceRegistration registro, CancellationToken cancellationToken)
        {
            Registrados[registro.ID] = true;
            Interlocked.Increment(ref _registros);
            return Task.CompletedTask;
        }
    }
}
