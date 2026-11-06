using System.Text.Json;

namespace Logistica.WebApi.Middleware;

// §11.9 DESIGN.md (S19): the single writer of the {codigo, mensaje} error body.
public static class RespuestasDeError
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task EscribirAsync(HttpResponse response, int statusCode, string codigo, string mensaje)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json";
        await response.WriteAsync(JsonSerializer.Serialize(new { codigo, mensaje }, SerializerOptions));
    }
}
