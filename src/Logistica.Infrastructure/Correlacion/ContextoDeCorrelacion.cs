using System.Text.RegularExpressions;

namespace Logistica.Infrastructure.Correlacion;

/// <summary>
/// H3 (REGLAS-MINIMAS): id de correlación ambiental del flujo async en curso. Lo fijan el
/// middleware HTTP (X-Correlation-Id) y el consumidor (propiedad AMQP correlation_id); lo leen
/// el escritor del outbox y los logs.
/// </summary>
public static partial class ContextoDeCorrelacion
{
    public const string Cabecera = "X-Correlation-Id";

    private static readonly AsyncLocal<string?> _actual = new();

    public static string? Actual => _actual.Value;

    /// <summary>Fija el id hasta el Dispose, que restaura el valor anterior.</summary>
    public static IDisposable Establecer(string id)
    {
        var anterior = _actual.Value;
        _actual.Value = id;
        return new Restaurar(anterior);
    }

    public static bool EsValido(string? valor) => valor is not null && Formato().IsMatch(valor);

    public static string Nuevo() => Guid.NewGuid().ToString("N");

    public static string ValidoONuevo(string? valor) => EsValido(valor) ? valor! : Nuevo();

    // \z y no $: $ admite un salto de línea final.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex Formato();

    private sealed class Restaurar(string? anterior) : IDisposable
    {
        public void Dispose() => _actual.Value = anterior;
    }
}
