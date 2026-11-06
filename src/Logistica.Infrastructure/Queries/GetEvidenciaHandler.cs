using System.Text.RegularExpressions;
using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Application.Rutas.Queries;
using Logistica.Domain.Rutas;
using Logistica.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Logistica.Infrastructure.Queries;

// §11.7 DESIGN.md (INC-5): evidences are read through this handler, never as public static files.
internal sealed partial class GetEvidenciaHandler(LogisticaDbContext context, IHostEnvironment environment)
    : IRequestHandler<GetEvidenciaQuery, EvidenciaArchivoDto>
{
    private const string CarpetaEvidencias = "evidencias";

    // {paradaId}-{timestamp}{ext} (§18.3), with the D-09 extensions. Anything else, including
    // "..", separators or encoded slashes, never reaches the file system.
    [GeneratedRegex(@"^(?<parada>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})-\d+(?<ext>\.(jpg|jpeg|png))$", RegexOptions.IgnoreCase)]
    private static partial Regex NombreValido();

    public async Task<EvidenciaArchivoDto> Handle(GetEvidenciaQuery request, CancellationToken cancellationToken)
    {
        var coincidencia = NombreValido().Match(request.Archivo ?? string.Empty);
        if (!coincidencia.Success || !Guid.TryParse(coincidencia.Groups["parada"].Value, out var paradaId))
            throw new DomainException(RutaErrors.EvidenciaNombreInvalido());

        var parada = await context.Set<ParadaEntrega>()
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == paradaId, cancellationToken);

        // Ownership is checked before existence, so a patient cannot probe which files exist.
        if (request.SoloPropias
            && (request.PacienteIdSolicitante is not { } pacienteId || parada is null || parada.PacienteId.Value != pacienteId))
            throw new AccesoDenegadoException(RutaErrors.EvidenciaAccesoDenegado());

        var rutaFisica = Path.Combine(environment.ContentRootPath, CarpetaEvidencias, request.Archivo!);
        if (parada is null || !File.Exists(rutaFisica))
            throw new DomainException(RutaErrors.EvidenciaNoEncontrada());

        var contentType = coincidencia.Groups["ext"].Value.ToLowerInvariant() == ".png" ? "image/png" : "image/jpeg";
        return new EvidenciaArchivoDto(rutaFisica, contentType);
    }
}
