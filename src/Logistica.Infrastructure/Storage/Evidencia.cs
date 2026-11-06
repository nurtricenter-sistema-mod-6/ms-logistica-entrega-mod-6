using System.Security.Cryptography;

namespace Logistica.Infrastructure.Storage;

// S25 (§14.2.6, §18.3 DESIGN.md): the binary evidence behind a constancia or an incidencia.
// A persistence record, not an aggregate: the domain only knows the URL. Immutable once
// created; LogisticaDbContext rejects any update or delete of a row.
public sealed class Evidencia
{
    private Evidencia(Guid id, Guid paradaId, string contentType, byte[] contenido)
    {
        Id = id;
        ParadaId = paradaId;
        ContentType = contentType;
        TamanoBytes = contenido.LongLength;
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(contenido));
        Contenido = contenido;
    }

    public Guid Id { get; }
    public Guid ParadaId { get; }
    public string ContentType { get; }
    public long TamanoBytes { get; }
    public string Sha256 { get; }
    public byte[] Contenido { get; }

    public string Url => $"/evidencias/{Id}";

    // The content type comes from the extension already checked against the D-09 whitelist
    // (EvidenciaArchivoValidator), never from the header sent by the client.
    public static Evidencia Crear(Guid paradaId, string extension, byte[] contenido) =>
        new(Guid.NewGuid(), paradaId, ContentTypeDe(extension), contenido);

    private static string ContentTypeDe(string extension) =>
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
}
