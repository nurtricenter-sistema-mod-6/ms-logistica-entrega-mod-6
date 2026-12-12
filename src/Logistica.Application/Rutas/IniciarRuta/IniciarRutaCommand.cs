using MediatR;
using Logistica.Application.Abstractions;

namespace Logistica.Application.Rutas.IniciarRuta;

internal sealed record IniciarRutaCommand(Guid RutaId, AccesoARuta? Acceso = null) : IRequest;
