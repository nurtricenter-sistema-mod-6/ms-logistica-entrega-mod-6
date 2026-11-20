namespace Logistica.Application.Tests.TestSupport;

// D7: fixed injectable clock so the instant a handler stamps is deterministic.
internal sealed class RelojFijo(DateTimeOffset ahora) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => ahora;
}
