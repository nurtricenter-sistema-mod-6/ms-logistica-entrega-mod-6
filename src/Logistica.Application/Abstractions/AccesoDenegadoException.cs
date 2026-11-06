using Joseco.DDD.Core.Results;

namespace Logistica.Application.Abstractions;

// §11.7, §11.9 DESIGN.md: the caller is authenticated and has a valid role, but the resource
// belongs to someone else (a patient asking for another patient's evidence). The middleware
// answers 403 with the error's {codigo, mensaje}. Joseco's ErrorType has no "Forbidden",
// so the HTTP status comes from this exception type, not from the error.
public sealed class AccesoDenegadoException(Error error) : Exception(error.Description)
{
    public Error Error { get; } = error;
}
