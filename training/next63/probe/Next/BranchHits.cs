using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace AgPrivacy.Next;

/// <summary>
/// One expert's winners for one synchronous call. Pass by ref, initialize with default and
/// dispose after ranking. Only the final detector output may outlive these borrowed spans.
/// </summary>
internal ref struct BranchHits
{
    private const int InlineCapacity = 4;

    // EntitySpan contains a managed type label. Let the GC track the inline slots.
    [InlineArray(InlineCapacity)]
    private struct LocalHits
    {
        private EntitySpan first;
    }

    private LocalHits local;
    private EntitySpan[]? rental;
    public int Count { get; private set; }

    /// <summary>Keep short lists inline and grow the rented array without changing insertion order.</summary>
    public void Add(EntitySpan hit)
    {
        if (rental is null && Count < InlineCapacity)
        {
            local[Count++] = hit;
            return;
        }
        if (rental is null || Count == rental.Length)
        {
            var next = ArrayPool<EntitySpan>.Shared.Rent(checked(Count * 2));
            AsSpan().CopyTo(next);
            if (rental is not null) ArrayPool<EntitySpan>.Shared.Return(rental, clearArray: true);
            rental = next;
        }
        rental[Count++] = hit;
    }

    /// <summary>Borrow exactly the populated slots until the next mutation or disposal of this owner.</summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<EntitySpan> AsSpan() =>
        rental is null ? local[..Count] : rental.AsSpan(0, Count);

    /// <summary>Match the original expert's ordering after suppression.</summary>
    public void SortByStart()
    {
        if (Count < 2) return;
        Span<EntitySpan> hits = rental is null ? local[..Count] : rental.AsSpan(0, Count);
        hits.Sort(static (x, y) => x.Start.CompareTo(y.Start));
    }

    /// <summary>Clear all pooled references, even after an exception in downstream ranking.</summary>
    public void Dispose()
    {
        if (rental is not null) ArrayPool<EntitySpan>.Shared.Return(rental, clearArray: true);
        rental = null;
        Count = 0;
    }
}
