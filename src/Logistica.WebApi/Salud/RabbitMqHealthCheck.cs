using Logistica.Infrastructure.Messaging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Logistica.WebApi.Salud;

/// <summary>
/// H2 (REGLAS-MINIMAS, L50 #13): /health comprueba que la conexión compartida con RabbitMQ
/// esté abierta o se pueda abrir. Con RabbitMq:Habilitado=false (tests, sin broker) no hay
/// relay ni consumidor que vigilar y la instancia no se marca como caída.
/// </summary>
public sealed class RabbitMqHealthCheck(IOptions<RabbitMqOptions> options, RabbitMqConexion conexion) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Habilitado)
            return HealthCheckResult.Healthy();

        try
        {
            // ObtenerConexion es síncrono: se espera con el token del health check para no
            // superar el timeout de Consul aunque el broker no responda.
            var abierta = await Task.Run(conexion.ObtenerConexion, cancellationToken).WaitAsync(cancellationToken);
            return abierta.IsOpen ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
