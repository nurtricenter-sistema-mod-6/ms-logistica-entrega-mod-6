using MediatR;

namespace Logistica.Application.Repartidores.Queries;

// S27 (A5): registering a repartidor answers the repartidor as this read returns it. The handler
// lives in Infrastructure/Queries/, like GetRepartidoresQuery.
public sealed record GetRepartidorByIdQuery(Guid RepartidorId) : IRequest<RepartidorDto>;
