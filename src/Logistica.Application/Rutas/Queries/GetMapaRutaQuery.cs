using MediatR;
using Logistica.Application.Abstractions;

namespace Logistica.Application.Rutas.Queries;

// HU-39 (demo). Devuelve la pagina HTML autocontenida con el recorrido dibujado (§11.3).
public sealed record GetMapaRutaQuery(Guid RutaId, AccesoARuta? Acceso = null) : IRequest<string>;
