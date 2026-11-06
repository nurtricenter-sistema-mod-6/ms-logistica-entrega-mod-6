namespace Logistica.Infrastructure.Queries;

// S23 (§14.2.5 DESIGN.md): dates are returned in Bolivia time, UTC-4 (America/La_Paz has no
// daylight saving time, so the offset is fixed).
internal static class HoraBolivia
{
    private static readonly TimeSpan Desfase = TimeSpan.FromHours(-4);

    public static DateTimeOffset De(DateTimeOffset instante) => instante.ToOffset(Desfase);
}
