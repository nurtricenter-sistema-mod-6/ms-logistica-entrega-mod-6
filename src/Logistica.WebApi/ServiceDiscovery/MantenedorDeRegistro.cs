using Consul;

namespace Logistica.WebApi.ServiceDiscovery;

/// <summary>Lo mínimo del agente de Consul que necesita el registro propio (R-1).</summary>
public interface IAgenteConsul
{
    Task<bool> EstaRegistradoAsync(string id, CancellationToken cancellationToken);
    Task RegistrarAsync(AgentServiceRegistration registro, CancellationToken cancellationToken);
}

public sealed class AgenteConsul : IAgenteConsul
{
    private readonly IConsulClient _consulClient;

    public AgenteConsul(IConsulClient consulClient) => _consulClient = consulClient;

    public async Task<bool> EstaRegistradoAsync(string id, CancellationToken cancellationToken) =>
        (await _consulClient.Agent.Services(cancellationToken)).Response.ContainsKey(id);

    public Task RegistrarAsync(AgentServiceRegistration registro, CancellationToken cancellationToken) =>
        _consulClient.Agent.ServiceRegister(registro, cancellationToken);
}

/// <summary>
/// R-1: Consul corre en modo -dev (en memoria) y pierde los registros al reiniciarse. Mientras la
/// instancia vive, cada <c>intervalo</c> comprueba que su registro siga en el agente y, si no está,
/// lo vuelve a crear. No se re-registra a ciegas para no reiniciar el estado del health check, y
/// no se rinde: Consul puede tardar lo que sea en volver.
/// </summary>
public sealed class MantenedorDeRegistro
{
    private readonly IAgenteConsul _agente;
    private readonly TimeSpan _intervalo;
    private readonly ILogger _logger;

    public MantenedorDeRegistro(IAgenteConsul agente, TimeSpan intervalo, ILogger logger)
    {
        _agente = agente;
        _intervalo = intervalo;
        _logger = logger;
    }

    public async Task MantenerAsync(AgentServiceRegistration registro, CancellationToken cancellationToken)
    {
        bool? consulDisponible = null; // para loguear solo los cambios de estado
        var registradoAlgunaVez = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!await _agente.EstaRegistradoAsync(registro.ID, cancellationToken))
                {
                    await _agente.RegistrarAsync(registro, cancellationToken);
                    _logger.LogInformation(
                        registradoAlgunaVez
                            ? "[ServiceDiscovery] Consul había perdido el registro; se volvió a registrar '{Id}' ({Address}:{Port})."
                            : "[ServiceDiscovery] Registrado en Consul como '{Id}' ({Address}:{Port}).",
                        registro.ID, registro.Address, registro.Port);
                    registradoAlgunaVez = true;
                }
                consulDisponible = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (consulDisponible != false)
                    _logger.LogWarning("[ServiceDiscovery] Consul no disponible ({Mensaje}); se reintenta cada {Segundos} s.", ex.Message, _intervalo.TotalSeconds);
                consulDisponible = false;
            }

            try
            {
                await Task.Delay(_intervalo, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
