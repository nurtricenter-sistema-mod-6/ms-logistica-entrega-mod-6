using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Logistica.IntegrationTests.Setup;

/// <summary>
/// JWT firmado igual que los que emite el API Gateway (el secreto lo inyecta la fábrica como Jwt:Secret), para
/// probar los endpoints protegidos sin levantar el Gateway.
/// </summary>
public static class TokenDePrueba
{
    /// <summary>Secreto que solo existe en los tests (S6): appsettings.json no trae ninguno y la fábrica lo inyecta.</summary>
    public const string Secreto = "secreto-de-pruebas-de-integracion-de-al-menos-32-bytes";

    // pacienteId: the "paciente_id" claim the gateway issues to a patient (DESIGN.md §11.7).
    // repartidorId: the "repartidor_id" claim the gateway issues to a linked repartidor (S4).
    public static string Generar(string rol, Guid? pacienteId = null, Guid? repartidorId = null) =>
        GenerarConRoles([rol], pacienteId, repartidorId);

    // S8 (REGLAS-MINIMAS): a token may carry the "rol" claim more than once (a list in the JSON).
    public static string GenerarConRoles(IReadOnlyCollection<string> roles, Guid? pacienteId = null, Guid? repartidorId = null)
    {
        var credenciales = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secreto)),
            SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, "tests") };
        claims.AddRange(roles.Select(rol => new Claim("rol", rol)));
        if (pacienteId is { } id)
            claims.Add(new Claim("paciente_id", id.ToString()));
        if (repartidorId is { } rid)
            claims.Add(new Claim("repartidor_id", rid.ToString()));

        var token = new JwtSecurityToken(
            issuer: "nurtricenter-gateway",
            audience: "nurtricenter-api",
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: credenciales);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
