using Logistica.Application.Abstractions;
using Logistica.Application.PaquetesRecibidos;
using Joseco.DDD.Core.Results;
using Logistica.Domain.Rutas;
using Microsoft.EntityFrameworkCore;

namespace Logistica.Infrastructure.Persistence;

// §14.4 DESIGN.md: PaqueteRecibido no es un agregado, pero sus cambios se guardan con los del
// agregado: este store solo agrega o modifica filas trackeadas y nunca llama a SaveChangesAsync.
// Los guarda el CommitAsync del UnitOfWork del handler, en una sola transaccion.
public sealed class PaqueteRecibidoStore(LogisticaDbContext context) : IPaqueteRecibidoStore
{
    public async Task UpsertAsync(PaqueteRecibido paquete, CancellationToken ct = default)
    {
        // I12: si el paqueteId ya existe, NO HACE NADA — ni inserta ni actualiza. Sobrescribir
        // devolveria a POR_ASIGNAR un paquete ya dentro de una ruta y permitiria asignarlo dos
        // veces, violando I9 en silencio (§9.3 DESIGN.md). Se mira tambien lo agregado y aun no
        // guardado: un mismo evento puede repetir el paqueteId.
        var existe = context.PaquetesRecibidos.Local.Any(p => p.PaqueteId == paquete.PaqueteId)
            || await context.PaquetesRecibidos.AnyAsync(p => p.PaqueteId == paquete.PaqueteId, ct);
        if (existe)
            return;

        await context.PaquetesRecibidos.AddAsync(paquete, ct);
    }

    public async Task<IReadOnlyCollection<PaqueteRecibido>> ObtenerPorAsignarAsync(CancellationToken ct = default) =>
        await context.PaquetesRecibidos
            .AsNoTracking()
            .Where(p => p.Estado == EstadoAsignacion.POR_ASIGNAR)
            .ToListAsync(ct);

    public async Task<IReadOnlyCollection<PaqueteRecibido>> ObtenerPorIdsAsync(IReadOnlyCollection<Guid> paqueteIds, CancellationToken ct = default) =>
        await context.PaquetesRecibidos
            .AsNoTracking()
            .Where(p => paqueteIds.Contains(p.PaqueteId))
            .ToListAsync(ct);

    // I9 (RN-17): only a package still POR_ASIGNAR can be assigned. CrearRutaCommandHandler read
    // the pool earlier without tracking; if another route took a package since then, this tracked
    // read no longer finds it. The xmin token (PaqueteRecibidoConfig) covers the window between
    // this read and the commit.
    public async Task MarcarAsignadosAsync(IReadOnlyCollection<Guid> paqueteIds, CancellationToken ct = default)
    {
        if (paqueteIds.Count == 0)
            return;

        var filas = await context.PaquetesRecibidos
            .Where(p => paqueteIds.Contains(p.PaqueteId) && p.Estado == EstadoAsignacion.POR_ASIGNAR)
            .ToListAsync(ct);

        if (filas.Count != paqueteIds.Distinct().Count())
            throw new DomainException(RutaErrors.PaqueteYaAsignado()); // I9 (RN-17)

        foreach (var fila in filas)
            context.Entry(fila).CurrentValues.SetValues(new { Estado = EstadoAsignacion.ASIGNADO });
    }

    public Task MarcarPorAsignarAsync(IReadOnlyCollection<Guid> paqueteIds, CancellationToken ct = default) =>
        CambiarEstadoAsync(paqueteIds, EstadoAsignacion.POR_ASIGNAR, ct);

    public async Task<IReadOnlyCollection<PaqueteRecibido>> ObtenerPorPacienteYFechasAsync(
        Guid pacienteId, IReadOnlyCollection<DateOnly> fechas, CancellationToken ct = default) =>
        await context.PaquetesRecibidos
            .AsNoTracking()
            .Where(p => p.PacienteId == pacienteId && fechas.Contains(p.FechaEntrega))
            .ToListAsync(ct);

    public Task MarcarDescartadosAsync(IReadOnlyCollection<Guid> paqueteIds, CancellationToken ct = default) =>
        CambiarEstadoAsync(paqueteIds, EstadoAsignacion.DESCARTADO, ct);

    public async Task<IReadOnlyCollection<PaqueteRecibido>> ConsultarAsync(DateOnly fecha, EstadoAsignacion? estado, CancellationToken ct = default) =>
        await context.PaquetesRecibidos
            .AsNoTracking()
            .Where(p => p.FechaEntrega == fecha && (estado == null || p.Estado == estado))
            .ToListAsync(ct);

    // El cambio de Estado se hace sobre el valor TRACKEADO, nunca reasignando la propiedad init
    // del record (§9.4 DESIGN.md: el read model es una proyeccion, no un objeto con comportamiento).
    private async Task CambiarEstadoAsync(IReadOnlyCollection<Guid> paqueteIds, EstadoAsignacion estado, CancellationToken ct)
    {
        if (paqueteIds.Count == 0)
            return;

        var filas = await context.PaquetesRecibidos
            .Where(p => paqueteIds.Contains(p.PaqueteId))
            .ToListAsync(ct);

        foreach (var fila in filas)
            context.Entry(fila).CurrentValues.SetValues(new { Estado = estado });
    }
}
