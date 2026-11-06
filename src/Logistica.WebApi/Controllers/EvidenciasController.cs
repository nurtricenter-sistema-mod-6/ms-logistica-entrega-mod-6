using Logistica.Application.Rutas.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Logistica.WebApi.Controllers;

// §11.7 DESIGN.md (INC-5): same URL that travels in constancia.urlEvidencia and
// incidencia.urlFoto, now behind authentication. Patients only see their own stops.
[ApiController]
[Authorize(Roles = "admin,repartidor,paciente")]
[Route("evidencias")]
public sealed class EvidenciasController(ISender sender) : ControllerBase
{
    [HttpGet("{archivo}")]
    public async Task<IActionResult> Obtener(string archivo, CancellationToken ct)
    {
        var soloPropias = !User.IsInRole("admin") && !User.IsInRole("repartidor");
        Guid? pacienteId = Guid.TryParse(User.FindFirst("paciente_id")?.Value, out var id) ? id : null;

        var evidencia = await sender.Send(new GetEvidenciaQuery(archivo, soloPropias, pacienteId), ct);
        return PhysicalFile(evidencia.RutaFisica, evidencia.ContentType);
    }
}
