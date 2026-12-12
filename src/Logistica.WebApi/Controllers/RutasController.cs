using Logistica.Application.Rutas.CancelarRuta;
using Logistica.Application.Rutas.CompletarRuta;
using Logistica.Application.Rutas.CrearRuta;
using Logistica.Application.Rutas.IniciarRuta;
using Logistica.Application.Rutas.OptimizarRuta;
using Logistica.Application.Rutas.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Logistica.WebApi.Controllers;

// §11.3 DESIGN.md. El origen del recorrido viaja en el cuerpo de "optimizar", no en la ruta ni
// en configuracion (§5.7). El mapa devuelve text/html, no JSON: es material de demostracion de
// RN-15 y no toca el dominio (§11.3).
[ApiController]
// HU-39: el repartidor consulta su ruta; crear, optimizar y cerrar rutas es del admin (AND con los de metodo).
// S4: un repartidor solo inicia, lee y ve el mapa de SUS rutas (claim repartidor_id, AccesoARuta).
[Authorize(Roles = "admin,repartidor")]
[Route("api/rutas")]
public sealed class RutasController(ISender sender) : ControllerBase
{
    [HttpPost]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<RutaDetalleDto>> Crear(CrearRutaRequest request, CancellationToken ct)
    {
        var rutaId = await sender.Send(new CrearRutaCommand(request.Fecha, request.RepartidorId, request.PaqueteIds), ct);
        return await RutaAsync(rutaId, ct);
    }

    [HttpPost("{id}/optimizar")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<RutaDetalleDto>> Optimizar(Guid id, OptimizarRutaRequest request, CancellationToken ct)
    {
        await sender.Send(
            new OptimizarRutaCommand(id, request.Calle, request.Zona, request.Ciudad, request.Referencia, request.Latitud, request.Longitud),
            ct);

        return await RutaAsync(id, ct);
    }

    [HttpPost("{id}/iniciar")]
    public async Task<ActionResult<RutaDetalleDto>> Iniciar(Guid id, CancellationToken ct)
    {
        await sender.Send(new IniciarRutaCommand(id, User.AccesoARuta()), ct);
        return await RutaAsync(id, ct);
    }

    [HttpPost("{id}/completar")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<RutaDetalleDto>> Completar(Guid id, CancellationToken ct)
    {
        await sender.Send(new CompletarRutaCommand(id), ct);
        return await RutaAsync(id, ct);
    }

    [HttpPost("{id}/cancelar")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<RutaDetalleDto>> Cancelar(Guid id, CancelarRutaRequest request, CancellationToken ct)
    {
        await sender.Send(new CancelarRutaCommand(id, request.Motivo), ct);
        return await RutaAsync(id, ct);
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<RutaDetalleDto>> ObtenerPorId(Guid id, CancellationToken ct)
    {
        var ruta = await sender.Send(new GetRutaByIdQuery(id, User.AccesoARuta()), ct);
        return Ok(ruta);
    }

    [HttpGet]
    public async Task<ActionResult<RutaDetalleDto>> ObtenerDelDia([FromQuery] Guid repartidorId, [FromQuery] DateOnly fecha, CancellationToken ct)
    {
        var ruta = await sender.Send(new GetRutaDelDiaQuery(repartidorId, fecha, User.AccesoARuta()), ct);
        return Ok(ruta);
    }

    [HttpGet("{id}/mapa")]
    public async Task<IActionResult> Mapa(Guid id, CancellationToken ct)
    {
        var html = await sender.Send(new GetMapaRutaQuery(id, User.AccesoARuta()), ct);
        return Content(html, "text/html");
    }

    // A5: every write answers the route as GET /api/rutas/{id} returns it.
    private async Task<ActionResult<RutaDetalleDto>> RutaAsync(Guid rutaId, CancellationToken ct) =>
        Ok(await sender.Send(new GetRutaByIdQuery(rutaId, User.AccesoARuta()), ct));
}

public sealed record CrearRutaRequest(DateOnly Fecha, Guid RepartidorId, IReadOnlyCollection<Guid> PaqueteIds);

public sealed record OptimizarRutaRequest(string Calle, string Zona, string Ciudad, string? Referencia, decimal Latitud, decimal Longitud);

public sealed record CancelarRutaRequest(string Motivo);
