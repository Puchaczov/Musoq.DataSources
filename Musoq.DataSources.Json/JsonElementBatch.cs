#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Musoq.Schema;

namespace Musoq.DataSources.Json;

/// <summary>Short structured projections share an owned document, with a different token for each row.</summary>
internal sealed class JsonElementBatch
{
    // Bound both parsing latency and the storage retained by a single escaping element.
    private const int MaximumValues = 128;
    private readonly byte[] _buffer = new byte[4096];
    private int _length;
    private int _count;

    public bool IsEmpty => _count == 0;

    public bool TryAppend(ReadOnlySpan<byte> value)
    {
        if (_count == MaximumValues || value.Length > _buffer.Length - _length - 2)
            return false;

        _buffer[_length++] = (byte)(_count == 0 ? '[' : ',');
        value.CopyTo(_buffer.AsSpan(_length));
        _length += value.Length;
        _count++;
        return true;
    }

    public JsonElement.ArrayEnumerator Drain()
    {
        _buffer[_length++] = (byte)']';
        var document = JsonElement.Parse(_buffer.AsSpan(0, _length));
        _count = _length = 0;
        return document.EnumerateArray();
    }

    internal readonly struct Reader(JsonElement element) : IQuerySourceFieldReader
    {
        public T Read<T>(int slot)
        {
            if (slot != 0)
                throw new ArgumentOutOfRangeException(nameof(slot));
            if (typeof(T) == typeof(JsonElement))
            {
                var result = element;
                return Unsafe.As<JsonElement, T>(ref result);
            }
            if (typeof(T) == typeof(JsonElement?))
            {
                JsonElement? result = element.ValueKind == JsonValueKind.Null ? null : element;
                return Unsafe.As<JsonElement?, T>(ref result);
            }

            throw new InvalidOperationException("Expected a JSON element projection.");
        }
    }
}
