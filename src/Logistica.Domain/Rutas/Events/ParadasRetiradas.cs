using Joseco.DDD.Core.Abstractions;
using Logistica.Domain.Shared;

namespace Logistica.Domain.Rutas.Events;

// I15 (§6.1, §8.1 DESIGN.md): stops removed from a PENDIENTE route because their contract or
// delivery date was cancelled. Internal fact: it is not translated to an integration event.
public sealed record ParadasRetiradas(
    RutaId RutaId,
    IReadOnlyCollection<PaqueteId> PaqueteIds,
    string Motivo) : DomainEvent;
