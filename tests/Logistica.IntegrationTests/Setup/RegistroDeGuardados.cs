using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Logistica.IntegrationTests.Setup;

// Records how many rows each SaveChanges wrote. Without an outer transaction every SaveChanges
// is its own commit, so an operation that writes in two of them is not atomic.
public sealed class RegistroDeGuardados : SaveChangesInterceptor
{
    private readonly ConcurrentQueue<int> _filasPorGuardado = new();

    public IReadOnlyList<int> FilasPorGuardado => _filasPorGuardado.ToList();

    public void Reiniciar() => _filasPorGuardado.Clear();

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        _filasPorGuardado.Enqueue(result);
        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }
}
