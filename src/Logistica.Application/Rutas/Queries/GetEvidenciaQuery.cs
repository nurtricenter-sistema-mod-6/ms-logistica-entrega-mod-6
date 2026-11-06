using MediatR;

namespace Logistica.Application.Rutas.Queries;

// §11.7 DESIGN.md. SoloPropias = the caller is a patient: the evidence must belong to one of
// their stops (PacienteIdSolicitante comes from the "paciente_id" claim, null if missing).
public sealed record GetEvidenciaQuery(string Archivo, bool SoloPropias, Guid? PacienteIdSolicitante)
    : IRequest<EvidenciaArchivoDto>;

public sealed record EvidenciaArchivoDto(string RutaFisica, string ContentType);
