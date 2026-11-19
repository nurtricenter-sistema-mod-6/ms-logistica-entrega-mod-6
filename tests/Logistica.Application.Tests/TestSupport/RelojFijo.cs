namespace Logistica.Application.Tests.TestSupport;

// S21 (INC-9): fixed injectable clock so the instant a handler stamps is deterministic.
internal sealed class RelojFijo(DateTimeOffset ahora) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => ahora;
}
