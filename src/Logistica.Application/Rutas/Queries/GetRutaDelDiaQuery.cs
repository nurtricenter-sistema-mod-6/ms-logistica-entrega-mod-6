using MediatR;
using Logistica.Application.Abstractions;

namespace Logistica.Application.Rutas.Queries;

// HU-39. RepartidorId se tipa ANTES de entrar al Where del handler (§5.3).
public sealed record GetRutaDelDiaQuery(Guid RepartidorId, DateOnly Fecha, AccesoARuta? Acceso = null) : IRequest<RutaDetalleDto>;
