namespace Logistica.Application.Abstractions;

// S4 (repartidor, §11.3): with the repartidor role, a route belongs to the repartidor of the
// "repartidor_id" claim. SoloPropias = the caller is a repartidor (the admin is not filtered);
// RepartidorIdSolicitante is null when the token carries no claim, and then everything is denied.
// Commands and queries take it as optional: null means unrestricted (admin and internal callers).
public sealed record AccesoARuta(bool SoloPropias, Guid? RepartidorIdSolicitante)
{
    // repartidorDeLaRuta is null when the route does not exist. Ownership is checked before
    // existence, as with evidences (§11.7): a repartidor cannot probe which routes exist.
    public void Verificar(Guid? repartidorDeLaRuta)
    {
        if (SoloPropias && (RepartidorIdSolicitante is not { } propio || repartidorDeLaRuta != propio))
            throw new AccesoDenegadoException();
    }
}
