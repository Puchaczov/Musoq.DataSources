#nullable enable

using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Threading;

// This file is linked into multiple providers. Sources supplying key hints
// to partitioned consumers store two 32-bit values in place of a 64-bit hash.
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

    // A hint is local to the current column. Grouping consumers must verify the
    // actual string because hints are never equality keys.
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

#if STRUCTURED_PARTITION_HINTS
        return FindOrAdd(existingColumn, sourceOrdinal, utf8, decodedValue, out slot);
    }

    private string FindOrAdd(
        ColumnPool? existingColumn, int sourceOrdinal, ReadOnlySpan<byte> utf8, string? decodedValue, out int slot)
    {
#endif
        var key = GetLookupKey(utf8);
        if (existingColumn?.TryGet(key, utf8, out var existing, out slot) == true)
            return existing;

#if STRUCTURED_PARTITION_HINTS
        // Keep the lock and allocation path out of the partition worker's lookup.
        return AddMissing(sourceOrdinal, key, utf8, decodedValue, out slot);
    }

    private string AddMissing(
        int sourceOrdinal, LookupKey key, ReadOnlySpan<byte> utf8, string? decodedValue, out int slot)
    {
        slot = -1;
#endif
        var decoded = decodedValue ?? Encoding.UTF8.GetString(utf8);
        var retainedSize = EstimateRetainedSize(utf8.Length, decoded.Length);

        lock (_sync)
        {
            if (_disabled != 0)
                return decoded;

            var column = _columns[sourceOrdinal];
            if (column == Saturated)
                return decoded;
            if (column is not null && column.TryGet(key, utf8, out var cached, out slot))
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

#if STRUCTURED_PARTITION_HINTS
            // Dense IDs keep the partition cache compact and survive table growth.
            slot = column.Count;
            var bytes = IsInline(utf8.Length) ? null : utf8.ToArray();
            column.Add(new Entry(key, slot, bytes, decoded), retainedSize);
#else
            slot = column.Add(new Entry(key, utf8.ToArray(), decoded), retainedSize);
#endif
            _retainedBytes += retainedSize;
            _retainedValueCount++;
            return decoded;
        }
    }

#if STRUCTURED_PARTITION_HINTS
    internal static uint GetPoolHash(ReadOnlySpan<byte> utf8) => GetLookupKey(utf8).Hash;

    private static bool IsInline(int length) => length is >= 4 and <= 16;

    private static LookupKey GetLookupKey(ReadOnlySpan<byte> utf8)
    {
        if (!IsInline(utf8.Length))
            return new LookupKey(GetOtherHash(utf8), utf8.Length, 0, 0);

        // The two words cover every byte. For fewer than eight bytes use overlapping
        // four-byte reads at both ends so even a short field never reads past its span.
        var end = utf8.Length - sizeof(uint);
        var step = Math.Min(end, sizeof(uint));
        var prefix = BinaryPrimitives.ReadUInt32LittleEndian(utf8) |
                     ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(utf8[step..]) << 32);
        var suffix = BinaryPrimitives.ReadUInt32LittleEndian(utf8[(end - step)..]) |
                     ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(utf8[end..]) << 32);
        var hash = BitOperations.Crc32C(BitOperations.Crc32C((uint)utf8.Length, prefix), suffix);
        return new LookupKey(hash, utf8.Length, prefix, suffix);
    }

    private static uint GetOtherHash(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length < 4)
            return unchecked((uint)StructuredUtf8Hash.Hash(utf8));

        var hash = new HashCode();
        hash.AddBytes(utf8);
        return unchecked((uint)hash.ToHashCode());
    }
#else
    private static ulong GetLookupKey(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length < 16)
            return StructuredUtf8Hash.Hash(utf8);

        var hash = new HashCode();
        hash.AddBytes(utf8);
        return unchecked((uint)hash.ToHashCode());
    }
#endif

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
#if STRUCTURED_PARTITION_HINTS
        // Non-inline entries retain a byte array in addition to the fixed key.
        var entryAndContainerOverhead = IsInline(utf8Length) ? 96 : 120;
#else
        const int entryAndContainerOverhead = 96;
#endif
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

#if STRUCTURED_PARTITION_HINTS
        public bool TryGet(LookupKey key, ReadOnlySpan<byte> utf8, out string value, out int slot)
        {
            var bucket = (int)key.Hash & (_entries.Length - 1);
            while (true)
            {
                var entry = Volatile.Read(ref _entries[bucket]);
                if (entry is null)
                    break;
                if (entry.Key == key && (entry.Utf8 is null || utf8.SequenceEqual(entry.Utf8)))
                {
                    slot = entry.Hint;
                    value = entry.Value;
                    return true;
                }

                bucket = (bucket + 1) & (_entries.Length - 1);
            }

            slot = -1;
            value = null!;
            return false;
        }

        public void Add(Entry entry, long retainedSize)
#else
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
#endif
        {
            var slot = (int)entry.Hash & (_entries.Length - 1);
            while (Volatile.Read(ref _entries[slot]) is not null)
                slot = (slot + 1) & (_entries.Length - 1);

            Volatile.Write(ref _entries[slot], entry);
            RetainedBytes += retainedSize;
            Count++;
#if !STRUCTURED_PARTITION_HINTS
            return slot;
#endif
        }
    }

#if STRUCTURED_PARTITION_HINTS
    private readonly record struct LookupKey(uint Hash, int Length, ulong Prefix, ulong Suffix);

    private sealed record Entry(LookupKey Key, int Hint, byte[]? Utf8, string Value)
    {
        public uint Hash => Key.Hash;
    }
#else
    private sealed record Entry(ulong Hash, byte[] Utf8, string Value);
#endif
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
