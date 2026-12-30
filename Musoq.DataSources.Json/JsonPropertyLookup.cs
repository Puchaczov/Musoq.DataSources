#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Musoq.DataSources.Structured;

namespace Musoq.DataSources.Json;

internal sealed class JsonPropertyLookup
{
    private readonly ulong[] _hashes;
    private readonly byte[][] _names;
    private readonly int[] _slots;

    public JsonPropertyLookup(string[] names)
    {
        _names = new byte[names.Length][];
        if (names.Length <= 2)
        {
            for (var index = 0; index < names.Length; index++)
                _names[index] = Encoding.UTF8.GetBytes(names[index]);
            _hashes = [];
            _slots = [];
            return;
        }

        var capacity = 4;
        while (capacity < names.Length * 2)
            capacity <<= 1;

        _hashes = new ulong[capacity];
        _slots = new int[capacity];

        for (var index = 0; index < names.Length; index++)
        {
            var utf8Name = Encoding.UTF8.GetBytes(names[index]);
            _names[index] = utf8Name;
            Insert(Hash(utf8Name), index);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Find(ref Utf8JsonReader reader)
    {
        if (_names.Length == 1 && !reader.ValueIsEscaped)
            return reader.ValueSpan.SequenceEqual(_names[0]) ? 0 : -1;

        return FindGeneral(ref reader);
    }

    private int FindGeneral(ref Utf8JsonReader reader)
    {
        if (reader.ValueIsEscaped)
        {
            for (var index = 0; index < _names.Length; index++)
                if (reader.ValueTextEquals(_names[index]))
                    return index;

            return -1;
        }

        var name = reader.ValueSpan;
        // Most properties of a wide object are irrelevant to a narrow projection.
        // Compare lengths and bytes directly before paying for a hash and probe.
        if (_names.Length <= 2)
        {
            if (_names.Length != 0 && name.SequenceEqual(_names[0]))
                return 0;
            return _names.Length == 2 && name.SequenceEqual(_names[1]) ? 1 : -1;
        }

        var hash = Hash(name);
        var mask = _slots.Length - 1;
        var slot = (int)hash & mask;

        while (_slots[slot] != 0)
        {
            var index = _slots[slot] - 1;
            if (_hashes[slot] == hash && name.SequenceEqual(_names[index]))
                return index;
            slot = (slot + 1) & mask;
        }

        return -1;
    }

    public static ulong Hash(ReadOnlySpan<byte> value)
    {
        return StructuredUtf8Hash.Hash(value);
    }

    private void Insert(ulong hash, int index)
    {
        var mask = _slots.Length - 1;
        var slot = (int)hash & mask;
        while (_slots[slot] != 0)
            slot = (slot + 1) & mask;

        _hashes[slot] = hash;
        _slots[slot] = index + 1;
    }
}
