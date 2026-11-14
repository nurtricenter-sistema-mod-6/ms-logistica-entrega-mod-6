using Joseco.DDD.Core.Results;
using Logistica.Application.Repartidores.Queries;
using Logistica.Domain.Repartidores;
using Logistica.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Logistica.Infrastructure.Queries;

// Same mapping as the list (QueryDtoMapper.ToDto), so the write and the read return the same shape.
internal sealed class GetRepartidorByIdHandler(LogisticaDbContext context) : IRequestHandler<GetRepartidorByIdQuery, RepartidorDto>
{
    public async Task<RepartidorDto> Handle(GetRepartidorByIdQuery request, CancellationToken cancellationToken)
    {
        var repartidor = await context.Repartidores
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == request.RepartidorId, cancellationToken)
            ?? throw new DomainException(RepartidorErrors.NoEncontrado());

        return QueryDtoMapper.ToDto(repartidor);
    }
}
