using Joseco.DDD.Core.Abstractions;

namespace Logistica.ContractTests.Testing;

// CT-04: the consumer contract test runs the real handler, which saves through the UnitOfWork.
// Persistence is not what this level proves (integration covers it), so the commit only records
// that it happened.
public sealed class FakeUnitOfWork : IUnitOfWork
{
    public bool Committed { get; private set; }

    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        Committed = true;
        return Task.CompletedTask;
    }
}
