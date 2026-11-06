using MediatR;

namespace Logistica.Application.Rutas.Queries;

// §11.7 DESIGN.md. SoloPropias = the caller is a patient: the evidence must belong to one of
// their stops (PacienteIdSolicitante comes from the "paciente_id" claim, null if missing).
// EvidenciaId is raw route text: the handler converts it with TryParse (S25).
public sealed record GetEvidenciaQuery(string EvidenciaId, bool SoloPropias, Guid? PacienteIdSolicitante)
    : IRequest<EvidenciaArchivoDto>;

// Sha256 (hex) is the strong ETag of the response: the row is immutable (§14.2.6).
public sealed record EvidenciaArchivoDto(byte[] Contenido, string ContentType, string Sha256);
