namespace Logistica.Application.Abstractions;

// §18.3 del DESIGN.md: puerto de almacenamiento de evidencias. La implementacion (S25,
// PostgresEvidenciaStorage) registra la evidencia en la misma unidad de trabajo que el agregado,
// sin guardar, y devuelve la URL relativa /evidencias/{evidenciaId} que sirve EvidenciasController.
public interface IEvidenciaStorage
{
    public Task<string> GuardarAsync(Stream archivo, Guid paradaId, string nombreArchivo, CancellationToken ct = default);
}
