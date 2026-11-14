namespace Logistica.Application.Abstractions;

// §11.7, §11.9 DESIGN.md: the caller is authenticated and has a valid role, but the resource
// belongs to someone else (a patient asking for another patient's evidence). The middleware
// answers 403 ACCESO_DENEGADO, the same code and message as a denied role (S26, T31): a 403
// never tells the caller which rule denied it. Joseco's ErrorType has no "Forbidden", so the
// HTTP status comes from this exception type.
public sealed class AccesoDenegadoException() : Exception("Acceso denegado a un recurso ajeno");
