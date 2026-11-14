using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Logistica.WebApi.Salud;

// H2 (REGLAS-MINIMAS, S27): /health responde el mismo JSON en todos los servicios,
// 200 o 503, sin descripciones ni excepciones (no expone el detalle de la falla).
public static class RespuestaSalud
{
    public const string BaseDeDatos = "baseDeDatos";
    public const string Broker = "broker";

    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Task EscribirAsync(HttpContext context, HealthReport reporte)
    {
        context.Response.ContentType = "application/json";
        var cuerpo = new
        {
            estado = Estado(reporte.Status),
            componentes = reporte.Entries.Select(e => new { nombre = e.Key, estado = Estado(e.Value.Status) }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(cuerpo, SerializerOptions));
    }

    private static string Estado(HealthStatus estado) =>
        estado == HealthStatus.Healthy ? "DISPONIBLE" : "NO_DISPONIBLE";
}
