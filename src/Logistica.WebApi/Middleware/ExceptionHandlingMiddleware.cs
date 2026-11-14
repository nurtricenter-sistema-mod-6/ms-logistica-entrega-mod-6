using Joseco.DDD.Core.Results;
using Logistica.Application.Abstractions;
using Logistica.Domain.Rutas;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Logistica.WebApi.Middleware;

// §11.9 DESIGN.md (REGLAS-MINIMAS D2, plan de adecuacion S19): the only place where an exception
// becomes an HTTP error. No client input produces a 500; every error answers {codigo, mensaje}.
// - DomainException: its ErrorType decides the status.
// - AccesoDenegadoException: 403 ACCESO_DENEGADO (resource of someone else; S26, T31).
// - ArgumentException: 400 (INC-S2, Joseco's Entity(Guid.Empty)).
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
            var error = ErroresGenericos.AccesoDenegado;
            await EscribirAsync(context, error.Status, error.Codigo, error.Mensaje);
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(ex, "ArgumentException traducida a 400 (INC-S2)");
            await EscribirAsync(context, StatusCodes.Status400BadRequest, "ARGUMENTO_INVALIDO", ex.Message);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && TraducirErrorDeBase(pg) is { } error)
        {
            logger.LogWarning(ex, "DbUpdateException {SqlState} ({Restriccion}) traducida a {Status}", pg.SqlState, pg.ConstraintName, error.Status);
            await EscribirAsync(context, error.Status, error.Codigo, error.Mensaje);
        }
        catch (Exception ex) when (EsBaseNoDisponible(ex))
        {
            logger.LogError(ex, "Base de datos no disponible en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, StatusCodes.Status503ServiceUnavailable, "SERVICIO_NO_DISPONIBLE",
                "El servicio no esta disponible en este momento. Intente nuevamente en unos segundos");
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client closed the connection: there is nobody to answer.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Excepcion no controlada en {Metodo} {Ruta}", context.Request.Method, context.Request.Path);
            await EscribirAsync(context, StatusCodes.Status500InternalServerError, "ERROR_INTERNO",
                "Error interno del servidor. Intente nuevamente o contacte al administrador");
        }
    }

    private sealed record ErrorDeBase(string Codigo, string Mensaje, int Status);

    private static readonly ErrorDeBase ConflictoDeDatos =
        new("CONFLICTO_DE_DATOS", "La operacion entra en conflicto con datos existentes", StatusCodes.Status409Conflict);

    // The named unique index returns the same catalog code as its prior check; the message never
    // includes Postgres text.
    private static ErrorDeBase? TraducirErrorDeBase(PostgresException pg) => pg.SqlState switch
    {
        PostgresErrorCodes.UniqueViolation when pg.ConstraintName == "UX_rutas_repartidor_activa" =>
            new(RutaErrors.RepartidorConRutaActiva().Code, RutaErrors.RepartidorConRutaActiva().Description, StatusCodes.Status409Conflict),
        PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation => ConflictoDeDatos,
        PostgresErrorCodes.StringDataRightTruncation or PostgresErrorCodes.NumericValueOutOfRange =>
            new("DATO_FUERA_DE_RANGO", "Un valor de la solicitud excede la longitud o el rango permitido", StatusCodes.Status400BadRequest),
        _ => null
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
        ErrorType.NotFound => StatusCodes.Status404NotFound,
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.Problem => StatusCodes.Status409Conflict, // S19: business errors are 400 or 409 (no 422 in BC6)
        _ => StatusCodes.Status400BadRequest
    };

    private static async Task EscribirAsync(HttpContext context, int status, string codigo, string mensaje)
    {
        if (context.Response.HasStarted)
            return;

        context.Response.Clear();
        await RespuestasDeError.EscribirAsync(context.Response, status, codigo, mensaje);
    }
}
