using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Domain.Rutas;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Logistica.WebApi.Middleware;

// §11.9 DESIGN.md (REGLAS-MINIMAS D2, plan de adecuacion S19): the only place where an exception
// becomes an HTTP error. No client input produces a 500; every error answers {codigo, mensaje}.
// The generic cases use the common catalog (S27, REGLAS-MINIMAS §2.2 D2.1), same as ms-contratos.
// - DomainException: its ErrorType decides the status (NotFound and Problem: S27, 400 and 409;
//   404 is only for a path that does not exist, never 422).
// - AccesoDenegadoException: 403 ACCESO_DENEGADO (resource of someone else; S26, T31).
// - Body too large (Kestrel or the multipart form limit): 413.
// - ArgumentException: 400 VALOR_INVALIDO (INC-S2, Joseco's Entity(Guid.Empty)), without the
//   exception text.
// - DbUpdateConcurrencyException: 409 CONFLICTO_DE_CONCURRENCIA.
// - DbUpdateException: race against a unique index or FK -> 409; text/number out of range -> 400.
// - Database unreachable: 503 SERVICIO_NO_DISPONIBLE, the client may retry.
// - Anything else: 500 ERROR_INTERNO with a fixed message, only for a real server bug.
public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (DomainException ex)
        {
            logger.LogWarning(ex, "DomainException {Codigo}: {Mensaje}", ex.Error.Code, ex.Error.Description);
            await EscribirAsync(context, MapearHttpStatus(ex.Error.Type), ex.Error.Code, ex.Error.Description);
        }
        catch (AccesoDenegadoException)
        {
            logger.LogWarning("Acceso denegado a un recurso ajeno en {Ruta}", context.Request.Path);
            await EscribirAsync(context, ErroresGenericos.AccesoDenegado);
        }
        catch (Exception ex) when (EsCuerpoDemasiadoGrande(ex))
        {
            logger.LogWarning(ex, "Cuerpo demasiado grande en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, ErroresGenericos.SolicitudDemasiadoGrande);
        }
        catch (BadHttpRequestException ex)
        {
            // Body unreadable at the HTTP level (unexpected end, invalid headers).
            logger.LogWarning(ex, "Solicitud HTTP inválida en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, ErroresGenericos.SolicitudInvalida);
        }
        catch (ArgumentException ex)
        {
            // INC-S2 safety net: Joseco's Entity(Guid.Empty) throws ArgumentException, not DomainException.
            logger.LogWarning(ex, "ArgumentException traducida a 400 (INC-S2)");
            await EscribirAsync(context, ErroresGenericos.ValorInvalido);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            logger.LogWarning(ex, "Conflicto de concurrencia en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, ErroresGenericos.ConflictoDeConcurrencia);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && TraducirErrorDeBase(pg) is { } error)
        {
            logger.LogWarning(ex, "DbUpdateException {SqlState} ({Restriccion}) traducida a {Status}", pg.SqlState, pg.ConstraintName, error.Status);
            await EscribirAsync(context, error);
        }
        catch (Exception ex) when (EsBaseNoDisponible(ex))
        {
            logger.LogError(ex, "Base de datos no disponible en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, ErroresGenericos.ServicioNoDisponible);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client closed the connection: there is nobody to answer.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Excepción no controlada en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, ErroresGenericos.ErrorInterno);
        }
    }

    // The named unique index returns the same catalog code as its prior check (I11); the message
    // never includes Postgres text.
    private static ErrorGenerico? TraducirErrorDeBase(PostgresException pg) => pg.SqlState switch
    {
        PostgresErrorCodes.UniqueViolation when pg.ConstraintName == "UX_rutas_repartidor_activa" =>
            new(StatusCodes.Status409Conflict, RutaErrors.RepartidorConRutaActiva().Code, RutaErrors.RepartidorConRutaActiva().Description),
        PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation => ErroresGenericos.ConflictoDeDatos,
        PostgresErrorCodes.StringDataRightTruncation or PostgresErrorCodes.NumericValueOutOfRange => ErroresGenericos.DatoFueraDeRango,
        _ => null
    };

    // Kestrel throws BadHttpRequestException(413) past MaxRequestBodySize; the form reader throws
    // InvalidDataException past its limits (multipart evidences).
    private static bool EsCuerpoDemasiadoGrande(Exception ex) => ex switch
    {
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => true,
        InvalidDataException => true,
        _ => false
    };

    private static bool EsBaseNoDisponible(Exception ex) => ex switch
    {
        NpgsqlException { IsTransient: true } => true,
        TimeoutException => true,
        DbUpdateException { InnerException: { } inner } => EsBaseNoDisponible(inner),
        InvalidOperationException { InnerException: { } inner } => EsBaseNoDisponible(inner),
        _ => false
    };

    private static int MapearHttpStatus(ErrorType type) => type switch
    {
        ErrorType.Validation => StatusCodes.Status400BadRequest,
        ErrorType.Failure => StatusCodes.Status400BadRequest,
        ErrorType.NotFound => StatusCodes.Status400BadRequest, // S27: 404 is only for a path that does not exist
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.Problem => StatusCodes.Status409Conflict, // S19: business errors are 400 or 409, never 422
        _ => StatusCodes.Status400BadRequest
    };

    private static Task EscribirAsync(HttpContext context, ErrorGenerico error) =>
        EscribirAsync(context, error.Status, error.Codigo, error.Mensaje);

    private static async Task EscribirAsync(HttpContext context, int status, string codigo, string mensaje)
    {
        if (context.Response.HasStarted)
            return;

        context.Response.Clear();
        await RespuestasDeError.EscribirAsync(context.Response, status, codigo, mensaje);
    }
}
