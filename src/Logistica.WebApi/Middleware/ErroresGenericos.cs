namespace Logistica.WebApi.Middleware;

// S27 (REGLAS-MINIMAS §2.2, D2.1): códigos y mensajes de los casos que no son de
// negocio, idénticos en los seis servicios y en el gateway. Ningún mensaje lleva
// el texto de una excepción; el detalle técnico va al log.
public sealed record ErrorGenerico(int Status, string Codigo, string Mensaje);

public static class ErroresGenericos
{
    public static readonly ErrorGenerico ErrorInterno = new(StatusCodes.Status500InternalServerError,
        "ERROR_INTERNO", "Ocurrió un error interno. Intente nuevamente o contacte al administrador.");

    public static readonly ErrorGenerico ServicioNoDisponible = new(StatusCodes.Status503ServiceUnavailable,
        "SERVICIO_NO_DISPONIBLE", "El servicio no está disponible en este momento. Intente nuevamente en unos segundos.");

    public static readonly ErrorGenerico ConflictoDeDatos = new(StatusCodes.Status409Conflict,
        "CONFLICTO_DE_DATOS", "La operación entra en conflicto con datos existentes.");

    public static readonly ErrorGenerico ConflictoDeConcurrencia = new(StatusCodes.Status409Conflict,
        "CONFLICTO_DE_CONCURRENCIA", "El recurso fue modificado por otra operación. Consúltelo de nuevo e intente otra vez.");

    public static readonly ErrorGenerico SolicitudInvalida = new(StatusCodes.Status400BadRequest,
        "SOLICITUD_INVALIDA", "La solicitud no es válida.");

    public static ErrorGenerico CampoInvalido(string campo) => new(StatusCodes.Status400BadRequest,
        "SOLICITUD_INVALIDA", $"El campo '{campo}' no tiene un valor válido.");

    public static readonly ErrorGenerico ValorInvalido = new(StatusCodes.Status400BadRequest,
        "VALOR_INVALIDO", "Un valor de la solicitud no es válido.");

    public static ErrorGenerico IdInvalido(string campo) => new(StatusCodes.Status400BadRequest,
        "ID_INVALIDO", $"El identificador '{campo}' no tiene un formato válido.");

    public static readonly ErrorGenerico DatoFueraDeRango = new(StatusCodes.Status400BadRequest,
        "DATO_FUERA_DE_RANGO", "Un valor de la solicitud excede la longitud o el rango permitido.");

    public static readonly ErrorGenerico SolicitudDemasiadoGrande = new(StatusCodes.Status413PayloadTooLarge,
        "SOLICITUD_DEMASIADO_GRANDE", "La solicitud supera el tamaño máximo permitido.");

    public static readonly ErrorGenerico TipoDeContenidoNoSoportado = new(StatusCodes.Status415UnsupportedMediaType,
        "TIPO_DE_CONTENIDO_NO_SOPORTADO", "El tipo de contenido de la solicitud no está soportado.");

    public static readonly ErrorGenerico RecursoNoEncontrado = new(StatusCodes.Status404NotFound,
        "RECURSO_NO_ENCONTRADO", "El recurso solicitado no existe.");

    public static readonly ErrorGenerico MetodoNoPermitido = new(StatusCodes.Status405MethodNotAllowed,
        "METODO_NO_PERMITIDO", "El método HTTP no está permitido en este recurso.");

    public static readonly ErrorGenerico NoAutenticado = new(StatusCodes.Status401Unauthorized,
        "NO_AUTENTICADO", "Se requiere un token válido emitido por el API Gateway.");

    public static readonly ErrorGenerico AccesoDenegado = new(StatusCodes.Status403Forbidden,
        "ACCESO_DENEGADO", "No tiene permiso para realizar esta operación.");

    // Respuesta de los errores del framework que llegan sin cuerpo (UseStatusCodePages).
    public static ErrorGenerico PorStatus(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => NoAutenticado,
        StatusCodes.Status403Forbidden => AccesoDenegado,
        StatusCodes.Status404NotFound => RecursoNoEncontrado,
        StatusCodes.Status405MethodNotAllowed => MetodoNoPermitido,
        StatusCodes.Status413PayloadTooLarge => SolicitudDemasiadoGrande,
        StatusCodes.Status415UnsupportedMediaType => TipoDeContenidoNoSoportado,
        StatusCodes.Status503ServiceUnavailable => ServicioNoDisponible,
        >= 500 => ErrorInterno,
        _ => SolicitudInvalida with { Status = status },
    };
}
