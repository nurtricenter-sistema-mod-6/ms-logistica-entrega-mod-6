using Logistica.Application.Rutas.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Logistica.WebApi.Controllers;

// §11.7 DESIGN.md (INC-5): the URL that travels in constancia.urlEvidencia and
// incidencia.urlFoto, behind authentication. Patients only see their own stops.
// S25: the evidence comes from PostgreSQL; ETag = SHA-256 of the immutable content.
[ApiController]
[Authorize(Roles = "admin,repartidor,paciente")]
[Route("evidencias")]
public sealed class EvidenciasController(ISender sender) : ControllerBase
{
    [HttpGet("{evidenciaId}")]
    public async Task<IActionResult> Obtener(string evidenciaId, CancellationToken ct)
    {
        var soloPropias = !User.IsInRole("admin") && !User.IsInRole("repartidor");
        Guid? pacienteId = Guid.TryParse(User.FindFirst("paciente_id")?.Value, out var id) ? id : null;

        var evidencia = await sender.Send(new GetEvidenciaQuery(evidenciaId, soloPropias, pacienteId), ct);

        // Personal data: browsers may cache it, shared caches may not.
        Response.Headers.CacheControl = "private";
        return File(evidencia.Contenido, evidencia.ContentType, lastModified: null,
            entityTag: new EntityTagHeaderValue($"\"{evidencia.Sha256}\""));
    }
}
