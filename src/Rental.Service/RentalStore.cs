using System.Collections.Concurrent;

namespace Scm4059.Rental.Service;

public sealed class RentalStore
{
    private readonly ConcurrentDictionary<string, RentalTransaction> _items = new(StringComparer.Ordinal);
    public SemaphoreSlim WriteGate { get; } = new(1, 1);
    public void Add(RentalTransaction transaction) => _items[transaction.Id] = transaction;
    public bool TryGet(string id, out RentalTransaction transaction) => _items.TryGetValue(id, out transaction!);
    public bool TryReplace(string id, RentalTransaction old, RentalTransaction updated) => _items.TryUpdate(id, updated, old);
    public IReadOnlyCollection<RentalTransaction> All() => _items.Values.OrderBy(x => x.CreatedAt).ToArray();
    public void Clear() => _items.Clear();
}
