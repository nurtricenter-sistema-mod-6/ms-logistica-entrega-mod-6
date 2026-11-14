using Joseco.DDD.Core.Results;

namespace Logistica.Domain.Shared;

public static class SharedErrors
{
    // S27 (REGLAS-MINIMAS D2.1): an empty id is the generic ID_INVALIDO case, with the field
    // name in camelCase, the same code and message a malformed id gets in the route.
    public static Error IdInvalido(string campo) =>
        new("ID_INVALIDO", $"El identificador '{campo}' no tiene un formato válido.", ErrorType.Validation);
}
