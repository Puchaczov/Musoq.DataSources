#nullable enable

using System;
using System.Text;
using System.Threading;

namespace Musoq.DataSources.Structured;

internal sealed class StructuredStringPool
{
    private const int InitialCapacity = 8192;
    public const int MaximumValuesPerColumn = 16384;
    public const long MaximumRetainedBytes = 8L * 1024 * 1024;

    private static readonly ColumnPool Saturated = new(0);
    private readonly ColumnPool?[] _columns;
    private int _saturatedColumns;
    private readonly object _sync = new();
    private int _disabled;
    private int _retainedValueCount;
    private long _retainedBytes;

    public StructuredStringPool(int columnCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(columnCount);
        _columns = new ColumnPool[columnCount];
    }

    public bool IsDisabled => Volatile.Read(ref _disabled) != 0;

    public long RetainedBytes
    {
        get
        {
            lock (_sync)
                return _retainedBytes;
        }
    }

    public int RetainedValueCount
    {
        get
        {
            lock (_sync)
                return _retainedValueCount;
        }
    }

    public void Disable()
    {
        lock (_sync)
        {
            if (_disabled == 0)
                DisableAndDiscard();
        }
    }

    public string GetOrAddUtf8(int sourceOrdinal, ReadOnlySpan<byte> utf8)
        => GetOrAddUtf8(sourceOrdinal, utf8, null);

    internal string GetOrAddUtf8(int sourceOrdinal, ReadOnlySpan<byte> utf8, string? decodedValue)
        => GetOrAddUtf8(sourceOrdinal, utf8, decodedValue, out _);

    // A hint is local to the current table. Rehashing can change it, but the canonical
    // string remains the same and callers verify identity before using a hint.
    internal string GetOrAddUtf8(
        int sourceOrdinal,
        ReadOnlySpan<byte> utf8,
        string? decodedValue,
        out int slot)
    {
        slot = -1;
        ArgumentOutOfRangeException.ThrowIfNegative(sourceOrdinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sourceOrdinal, _columns.Length);

        if (IsDisabled)
            return decodedValue ?? Encoding.UTF8.GetString(utf8);

        var existingColumn = Volatile.Read(ref _columns[sourceOrdinal]);
        if (existingColumn == Saturated)
            return decodedValue ?? Encoding.UTF8.GetString(utf8);

        var hash = GetPoolHash(utf8);
        if (existingColumn?.TryGet(hash, utf8, out var existing, out slot) == true)
            return existing;

        var decoded = decodedValue ?? Encoding.UTF8.GetString(utf8);
        var retainedSize = EstimateRetainedSize(utf8.Length, decoded.Length);

        lock (_sync)
        {
            if (_disabled != 0)
                return decoded;

            var column = _columns[sourceOrdinal];
            if (column == Saturated)
                return decoded;
            if (column is not null && column.TryGet(hash, utf8, out var cached, out slot))
                return cached;

            if (column?.Count == MaximumValuesPerColumn)
            {
                DiscardColumn(sourceOrdinal, column);
                return decoded;
            }

            var capacity = column is null ? InitialCapacity : column.NextCapacity;
            // Keep space for both tables until the new one can be published.
            var tableBytes = capacity == 0 ? 0 : ColumnPool.TableBytes(capacity);
            if (retainedSize + tableBytes > MaximumRetainedBytes - _retainedBytes)
            {
                DisableAndDiscard();
                return decoded;
            }

            if (column is null || capacity != 0)
            {
                var replacement = new ColumnPool(capacity);
                if (column is not null)
                {
                    replacement.CopyFrom(column);
                    _retainedBytes -= column.RetainedBytes;
                }

                _retainedBytes += replacement.RetainedBytes;
                Volatile.Write(ref _columns[sourceOrdinal], replacement);
                column = replacement;
            }

            slot = column.Add(new Entry(hash, utf8.ToArray(), decoded), retainedSize);
            _retainedBytes += retainedSize;
            _retainedValueCount++;
            return decoded;
        }
    }

    private static ulong GetPoolHash(ReadOnlySpan<byte> utf8)
    {
        // Keep short keys cheap. For longer values let the runtime mix blocks
        // instead of depending on the result of every previous byte. Slots
        // are process-local hints and a hit still requires full byte equality.
        if (utf8.Length < 16)
            return StructuredUtf8Hash.Hash(utf8);

        var hash = new HashCode();
        hash.AddBytes(utf8);
        return unchecked((uint)hash.ToHashCode());
    }

    private void DiscardColumn(int ordinal, ColumnPool column)
    {
        _retainedValueCount -= column.Count;
        _retainedBytes -= column.RetainedBytes;
        Volatile.Write(ref _columns[ordinal], Saturated);
        if (++_saturatedColumns == _columns.Length)
            DisableAndDiscard();
    }

    private static long EstimateRetainedSize(int utf8Length, int characterCount)
    {
        const int entryAndContainerOverhead = 96;
        return checked(entryAndContainerOverhead + utf8Length + characterCount * sizeof(char));
    }

    private void DisableAndDiscard()
    {
        Array.Clear(_columns);
        _retainedBytes = 0;
        _retainedValueCount = 0;
        Volatile.Write(ref _disabled, 1);
    }

    private sealed class ColumnPool(int capacity)
    {
        private readonly Entry?[] _entries = new Entry[capacity];

        public int Count { get; private set; }

        public long RetainedBytes { get; private set; } = TableBytes(capacity);

        public int NextCapacity => Count == _entries.Length / 2 ? _entries.Length * 2 : 0;

        public static long TableBytes(int size) => size * sizeof(long) + 80L;

        // Only the writer holding the pool lock mutates tables. Readers already in flight
        // can finish probing the old one without seeing a partially relocated chain.
        public void CopyFrom(ColumnPool previous)
        {
            foreach (var entry in previous._entries)
            {
                if (entry is not null)
                    Add(entry, 0);
            }

            RetainedBytes += previous.RetainedBytes - TableBytes(previous._entries.Length);
        }

        public bool TryGet(ulong hash, ReadOnlySpan<byte> utf8, out string value, out int slot)
        {
            slot = (int)hash & (_entries.Length - 1);
            while (true)
            {
                var entry = Volatile.Read(ref _entries[slot]);
                if (entry is null)
                    break;
                if (entry.Hash == hash && utf8.SequenceEqual(entry.Utf8))
                {
                    value = entry.Value;
                    return true;
                }

                slot = (slot + 1) & (_entries.Length - 1);
            }

            slot = -1;
            value = null!;
            return false;
        }

        public int Add(Entry entry, long retainedSize)
        {
            var slot = (int)entry.Hash & (_entries.Length - 1);
            while (Volatile.Read(ref _entries[slot]) is not null)
                slot = (slot + 1) & (_entries.Length - 1);

            Volatile.Write(ref _entries[slot], entry);
            RetainedBytes += retainedSize;
            Count++;
            return slot;
        }
    }

    private sealed record Entry(ulong Hash, byte[] Utf8, string Value);
}

internal static class StructuredUtf8Hash
{
    public static ulong Hash(ReadOnlySpan<byte> value)
    {
        const ulong offset = 14695981039346656037;
        const ulong prime = 1099511628211;
        var hash = offset;

        foreach (var item in value)
        {
            hash ^= item;
            hash *= prime;
        }

        return hash;
    }
}
