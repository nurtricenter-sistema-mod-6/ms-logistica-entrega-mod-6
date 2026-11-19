using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Logistica.Application.Abstractions;

// REGLAS-MINIMAS M7 (INC-36): every event keeps its producer's style (.NET camelCase, Python
// snake_case) and the consumer tolerates both. The payload's property names are rewritten from
// snake_case to camelCase and then read with the web defaults (case-insensitive), so one record
// reads `paciente_id`, `pacienteId` and `PacienteId` alike.
public static class PayloadIntegracion
{
    private static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web);

    // Throws JsonException when the text is not JSON, so the processor sends it to the DLQ (M3).
    public static T? Deserializar<T>(string payloadJson)
    {
        JsonNode? nodo;
        try
        {
            nodo = JsonNode.Parse(payloadJson);
        }
        catch (JsonException ex) when (ex.GetType() != typeof(JsonException))
        {
            // The reader throws an internal subtype; the contract is a plain JsonException.
            throw new JsonException(ex.Message, ex);
        }

        return nodo is null ? default : ANormalizado(nodo).Deserialize<T>(Opciones);
    }

    private static JsonNode? ANormalizado(JsonNode? nodo) => nodo switch
    {
        JsonObject objeto => new JsonObject(objeto.Select(p =>
            KeyValuePair.Create(ACamelCase(p.Key), ANormalizado(p.Value?.DeepClone())))),
        JsonArray arreglo => new JsonArray(arreglo.Select(e => ANormalizado(e?.DeepClone())).ToArray()),
        _ => nodo?.DeepClone(),
    };

    private static string ACamelCase(string nombre)
    {
        if (!nombre.Contains('_'))
            return nombre;

        var partes = nombre.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var resultado = new StringBuilder(partes.Length == 0 ? nombre : partes[0]);
        foreach (var parte in partes.Skip(1))
            resultado.Append(char.ToUpperInvariant(parte[0])).Append(parte[1..]);
        return resultado.ToString();
    }
}
