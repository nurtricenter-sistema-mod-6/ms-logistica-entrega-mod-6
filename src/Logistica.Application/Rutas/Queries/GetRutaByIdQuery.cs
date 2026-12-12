using MediatR;
using Logistica.Application.Abstractions;

namespace Logistica.Application.Rutas.Queries;

public sealed record GetRutaByIdQuery(Guid RutaId, AccesoARuta? Acceso = null) : IRequest<RutaDetalleDto>;
