using Logistica.Application.Abstractions;
using Logistica.Infrastructure.Persistence;

namespace Logistica.Infrastructure.Storage;

// S25 (§18.3 DESIGN.md): the evidence is added to the DbContext WITHOUT saving. It is written
// by the same UnitOfWork.CommitAsync as the constancia or incidencia, so a rejection by the
// domain (I4, I5, I14) leaves no evidence behind.
//
// LOG-INC-1, Option A: the D-09 extension/size guard lives in Application
// (EvidenciaArchivoValidator); this class receives the stream already validated.
public sealed class PostgresEvidenciaStorage(LogisticaDbContext context) : IEvidenciaStorage
{
    public async Task<string> GuardarAsync(Stream archivo, Guid paradaId, string nombreArchivo, CancellationToken ct = default)
    {
        using var memoria = new MemoryStream();
        await archivo.CopyToAsync(memoria, ct);

        var evidencia = Evidencia.Crear(paradaId, Path.GetExtension(nombreArchivo), memoria.ToArray());
        context.Evidencias.Add(evidencia);

        return evidencia.Url;
    }
}
