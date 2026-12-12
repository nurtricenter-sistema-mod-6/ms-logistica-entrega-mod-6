using System.Security.Claims;
using Logistica.Application.Abstractions;

namespace Logistica.WebApi.Controllers;

// S4 (repartidor): the route endpoints admit admin and repartidor. Only the repartidor is
// filtered, by the "repartidor_id" claim the gateway issues once the admin links the user.
internal static class AccesoARutaClaims
{
    public static AccesoARuta AccesoARuta(this ClaimsPrincipal usuario) => new(
        SoloPropias: !usuario.IsInRole("admin"),
        RepartidorIdSolicitante: Guid.TryParse(usuario.FindFirst("repartidor_id")?.Value, out var id) ? id : null);
}
