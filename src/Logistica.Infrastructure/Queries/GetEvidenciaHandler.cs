using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Application.Rutas.Queries;
using Logistica.Domain.Rutas;
using Logistica.Domain.Shared;
using Logistica.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Logistica.Infrastructure.Queries;

// §11.7 DESIGN.md (INC-5): evidences are read through this authorized handler.
// S25 (§14.2.6): they are rows of the `evidencias` table, joined to their stop for ownership.
internal sealed class GetEvidenciaHandler(LogisticaDbContext context)
    : IRequestHandler<GetEvidenciaQuery, EvidenciaArchivoDto>
{
    public async Task<EvidenciaArchivoDto> Handle(GetEvidenciaQuery request, CancellationToken cancellationToken)
    {
        // INC-27 (S27, D2.1): a malformed id is the generic ID_INVALIDO, like any other route id.
        if (!Guid.TryParse(request.EvidenciaId, out var evidenciaId))
            throw new DomainException(SharedErrors.IdInvalido("evidenciaId"));

        // Metadata first, without the bytes: a denied request never loads the content.
        var meta = await (
                from e in context.Evidencias.AsNoTracking()
                join p in context.Set<ParadaEntrega>().AsNoTracking() on e.ParadaId equals p.Id
                where e.Id == evidenciaId
                select new { e.ContentType, e.Sha256, p.PacienteId })
            .FirstOrDefaultAsync(cancellationToken);

        // Ownership is checked before existence, so a patient cannot probe which evidences exist.
        if (request.SoloPropias
            && (request.PacienteIdSolicitante is not { } pacienteId || meta is null || meta.PacienteId.Value != pacienteId))
            throw new AccesoDenegadoException();

        if (meta is null)
            throw new DomainException(RutaErrors.EvidenciaNoEncontrada());

        var contenido = await context.Evidencias.AsNoTracking()
            .Where(e => e.Id == evidenciaId)
            .Select(e => e.Contenido)
            .SingleAsync(cancellationToken);

        return new EvidenciaArchivoDto(contenido, meta.ContentType, meta.Sha256);
    }
}
