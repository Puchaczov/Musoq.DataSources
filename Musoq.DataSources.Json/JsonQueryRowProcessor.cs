#nullable enable

using System;
using System.Collections.Generic;
using System.Buffers.Text;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using Musoq.DataSources.Common;
using Musoq.DataSources.Structured;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Json;

internal readonly record struct JsonFieldSlice(int Start, int Length, bool Escaped);

internal sealed class JsonQueryRowProcessor<TRow, TMaterializer> : IJsonRecordProcessor
    where TMaterializer : struct, IQueryRowMaterializer<TRow>
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    private readonly IChunkWriter<TRow> _writer;
    private readonly StructuredComputedPlan<FieldReader>? _computed;
    private readonly JsonElementBatch? _elements;
    private readonly JsonPropertyLookup? _lookup;
    private readonly JsonPredicateEvaluator _filter;
    private JsonPredicateEvaluator _predicate;
    private JsonPredicateEvaluator? _combined;
    private long _previousEmitted;
    private readonly JsonStringReuse? _reuse;
    private readonly Musoq.Schema.Diagnostics.SourceDiagnostics _diagnostics;
    private readonly DataSourceProgressReporter? _progress;
    private readonly CancellationToken _cancellationToken;
    private readonly JsonFieldSlice[] _fields;
    private readonly int[] _sourceOrdinals;
    private readonly StructuredStringPool _stringPool;
    private readonly bool[] _nullable;
    private readonly string[] _fieldNames;
    private readonly long? _take;
    private List<TRow>? _chunk;
    private long _skipRemaining;
    private long _emitted;

    public JsonQueryRowProcessor(
        StructuredSchemaSnapshot snapshot,
        SourceExecutionContext context,
        QueryRowShape shape,
        IChunkWriter<TRow> writer,
        DataSourceProgressReporter? progress,
        CancellationToken cancellationToken)
    {
        StructuredComputedLayout.Validate(shape, context.Plan);
        if (shape.Fields.Any(field => field.ComputedProjection is not null))
        {
            var available = snapshot.Columns.Select(column =>
            {
                var declared = context.AllColumns.FirstOrDefault(field => field.ColumnName == column.Name);
                var type = declared?.ColumnType ?? column.ClrType;
                return new QueryRowField(column.SourceOrdinal, column.SourceOrdinal, column.Name, type,
                    !type.IsValueType || Nullable.GetUnderlyingType(type) is not null);
            }).ToArray();
            var computedLayout = new StructuredComputedLayout(shape, available);
            _computed = new StructuredComputedPlan<FieldReader>(computedLayout);
            shape = computedLayout.Input;
        }
        _writer = writer;
        if (_computed is null && snapshot.RowCount >= 32 && context.Plan.AcceptedTake is not < 32 &&
            shape.Fields is [var projected] &&
            projected.SourceReadType == (projected.IsNullable ? typeof(JsonElement?) : typeof(JsonElement)))
            _elements = new JsonElementBatch();
        _diagnostics = context.Diagnostics;
        _reuse = JsonStringReuse.Create(shape, context.Plan.AcceptedPredicate);
        _progress = progress;
        _cancellationToken = cancellationToken;
        _skipRemaining = context.Plan.AcceptedSkip ?? 0;
        _take = context.Plan.AcceptedTake;
        _fields = new JsonFieldSlice[shape.Fields.Count];
        _sourceOrdinals = new int[shape.Fields.Count];
        _stringPool = snapshot.StringPool;
        _nullable = shape.Fields.Select(field => field.IsNullable).ToArray();
        _fieldNames = shape.Fields.Select(field => field.Name).ToArray();
        foreach (var field in shape.Fields)
        {
            if (!snapshot.TryGetColumn(field.Name, out var column))
                throw new StructuredUnknownColumnException(field.Name, snapshot.Identity.CanonicalPath);
            _sourceOrdinals[field.Slot] = column.SourceOrdinal;
            if (field.FieldType == typeof(object))
                throw new InvalidOperationException($"JSON column '{field.Name}' needs a concrete declared type.");
        }

        _filter = _predicate = JsonPredicateEvaluator.Create(snapshot, context.Plan.AcceptedPredicate,
            JsonRowLayout.Create(snapshot, context), _fieldNames, _reuse);
        if (!_predicate.CollectsFields)
            _lookup = new JsonPropertyLookup(_fieldNames);
    }

    internal bool CollectsFields => _predicate.CollectsFields;
    internal int ReuseSlots => _reuse?.Strings.Slots ?? 0;
    internal int RetainedDecodedStrings => _reuse?.Strings.Retained ?? 0;
    public long RowsRead { get; private set; }

    public bool Process(ReadOnlySpan<byte> record)
    {
        if (_reuse is null) return ProcessRecord(record);
        try { return ProcessRecord(record); }
        finally { _reuse.Strings.Clear(); }
    }

    public void Dispose()
    {
        _reuse?.Strings.Clear();
        _reuse?.Strings.Report(_diagnostics);
        _chunk = null;
    }

    private bool ProcessRecord(ReadOnlySpan<byte> record)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        // Use the preceding block's emitted rows so an accepted SKIP doesn't encourage collection.
        if (_fields.Length is >= 3 and <= 8 && _filter.HasTerms && RowsRead != 0 && RowsRead % 32 == 0)
        {
            _predicate = _emitted - _previousEmitted >= 8
                ? _combined ??= _filter.CollectOutputs(_fieldNames)
                : _filter;
            _previousEmitted = _emitted;
        }

        RowsRead++;
        _progress?.RowRead();
        if (_predicate.HasTerms &&
            !_predicate.Matches(record, ReaderOptions, _predicate.CollectsFields ? _fields : default))
            return true;
        if (_skipRemaining > 0)
        {
            _skipRemaining--;
            return true;
        }

        if (_take.HasValue && _emitted >= _take.Value)
            return false;

        if (!_predicate.CollectsFields && _lookup is not null)
            ReadProjectedFields(record, _lookup);

        if (_elements is null || !BufferElement(record, _elements))
            Materialize(record);
        _emitted++;
        return !_take.HasValue || _emitted < _take.Value;
    }

    private bool BufferElement(ReadOnlySpan<byte> record, JsonElementBatch elements)
    {
        var field = _fields[0];
        var value = field.Length == 0 ? "null"u8 : record.Slice(field.Start, field.Length);
        if (!_nullable[0] && value.SequenceEqual("null"u8))
        {
            FlushElements();
            return false;
        }
        if (elements.TryAppend(value))
            return true;
        FlushElements();
        return elements.TryAppend(value);
    }

    private void Materialize(ReadOnlySpan<byte> record)
    {
        var fields = new FieldReader(record, this);
        TRow row;
        if (_computed is null) row = TMaterializer.Materialize(ref fields);
        else
        {
            var computedReader = new StructuredComputedReader<FieldReader>(fields, _computed);
            row = TMaterializer.Materialize(ref computedReader);
        }
        AddRow(row);
    }

    private void AddRow(TRow row)
    {
        _chunk ??= new List<TRow>(RowChunking.DefaultChunkSize);
        _chunk.Add(row);
        if (_chunk.Count == RowChunking.DefaultChunkSize)
            WriteChunk();
    }

    private void FlushElements()
    {
        if (_elements is not { IsEmpty: false })
            return;

        _cancellationToken.ThrowIfCancellationRequested();
        foreach (var value in _elements.Drain())
        {
            var reader = new JsonElementBatch.Reader(value);
            AddRow(TMaterializer.Materialize(ref reader));
        }
    }

    private void ReadProjectedFields(ReadOnlySpan<byte> record, JsonPropertyLookup lookup)
    {
        _fields.AsSpan().Clear();
        var reader = new Utf8JsonReader(record, true, new JsonReaderState(ReaderOptions));
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A framed JSON row must be an object.");
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("A JSON object must contain property names and values.");
            var slot = lookup.Find(ref reader);
            if (!reader.Read())
                throw new JsonException("A JSON property has no value.");
            if (slot < 0)
            {
                if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
                    reader.Skip();
                continue;
            }
            var start = checked((int)reader.TokenStartIndex);
            var escaped = reader.ValueIsEscaped;
            if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
                reader.Skip();
            _fields[slot] = new JsonFieldSlice(start, checked((int)reader.BytesConsumed - start), escaped);
        }
    }

    public void Complete()
    {
        FlushElements();
        WriteChunk();
    }

    private void WriteChunk()
    {
        if (_chunk is not { Count: > 0 })
            return;
        _writer.Write(_chunk);
        _chunk = null;
    }

    private readonly ref struct FieldReader : IQuerySourceFieldReader
    {
        private readonly ReadOnlySpan<byte> _record;
        private readonly JsonQueryRowProcessor<TRow, TMaterializer> _owner;

        public FieldReader(ReadOnlySpan<byte> record, JsonQueryRowProcessor<TRow, TMaterializer> owner)
        {
            _record = record;
            _owner = owner;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Read<T>(int slot)
        {
            ref readonly var field = ref _owner._fields[slot];
            if (field.Length == 0)
                return ReadNull<T>(slot);
            var json = _record.Slice(field.Start, field.Length);
            if (json.SequenceEqual("null"u8))
                return ReadNull<T>(slot);
            if (typeof(T) == typeof(string) && json[0] == (byte)'"' && _owner._reuse is { } reuse &&
                reuse.TryReadOutput(slot, field.Start, out var decoded))
            {
                var value = field.Escaped ? decoded : _owner._stringPool.GetOrAddUtf8(_owner._sourceOrdinals[slot], json[1..^1], decoded);
                return Unsafe.As<string, T>(ref value);
            }
            if (typeof(T) == typeof(string) && json[0] == (byte)'"' && !field.Escaped)
            {
                var value = _owner._stringPool.GetOrAddUtf8(_owner._sourceOrdinals[slot], json[1..^1]);
                return Unsafe.As<string?, T>(ref value);
            }
            return ReadConverted<T>(slot);
        }

        private T ReadConverted<T>(int slot)
        {
            try
            {
                return ReadValue<T>(slot);
            }
            catch (Exception exception) when (exception is JsonException or OverflowException or FormatException)
            {
                throw new FormatException($"JSON value for column '{_owner._fieldNames[slot]}' cannot be converted to {typeof(T)}.", exception);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private T ReadValue<T>(int slot)
        {
            ref readonly var field = ref _owner._fields[slot];
            if (field.Length == 0)
                return ReadNull<T>(slot);
            var json = _record.Slice(field.Start, field.Length);
            if (typeof(T) == typeof(string) && json[0] == (byte)'"')
            {
                var value = field.Escaped
                    ? JsonSerializer.Deserialize<string>(json)
                    : _owner._stringPool.GetOrAddUtf8(_owner._sourceOrdinals[slot], json[1..^1]);
                return Unsafe.As<string?, T>(ref value);
            }
            if (json.SequenceEqual("null"u8))
                return ReadNull<T>(slot);
            // Closed generic numeric reads are folded by the JIT and never box values.
            if (typeof(T) == typeof(long))
            {
                var value = ReadInt64(json);
                return Unsafe.As<long, T>(ref value);
            }
            if (typeof(T) == typeof(long?))
            {
                long? value = ReadInt64(json);
                return Unsafe.As<long?, T>(ref value);
            }
            if (typeof(T) == typeof(decimal))
            {
                var value = ReadDecimal(json);
                return Unsafe.As<decimal, T>(ref value);
            }
            if (typeof(T) == typeof(decimal?))
            {
                decimal? value = ReadDecimal(json);
                return Unsafe.As<decimal?, T>(ref value);
            }
            if (typeof(T) == typeof(double))
            {
                var value = ReadDouble(json);
                return Unsafe.As<double, T>(ref value);
            }
            if (typeof(T) == typeof(double?))
            {
                double? value = ReadDouble(json);
                return Unsafe.As<double?, T>(ref value);
            }
            if (typeof(T) == typeof(bool))
            {
                var value = ReadBoolean(json);
                return Unsafe.As<bool, T>(ref value);
            }
            if (typeof(T) == typeof(bool?))
            {
                bool? value = ReadBoolean(json);
                return Unsafe.As<bool?, T>(ref value);
            }
            return JsonSerializer.Deserialize<T>(json)!;
        }

        private static long ReadInt64(ReadOnlySpan<byte> json)
        {
            if (Utf8Parser.TryParse(json, out long value, out var consumed) && consumed == json.Length)
                return value;
            throw new JsonException("JSON integer cannot be represented by the declared Int64 field.");
        }

        private static decimal ReadDecimal(ReadOnlySpan<byte> json)
        {
            if (Utf8Parser.TryParse(json, out decimal value, out var consumed) && consumed == json.Length)
                return value;
            throw new JsonException("JSON number cannot be represented by the declared Decimal field.");
        }

        private static double ReadDouble(ReadOnlySpan<byte> json)
        {
            if (Utf8Parser.TryParse(json, out double value, out var consumed) && consumed == json.Length)
                return value;
            throw new JsonException("JSON number cannot be represented by the declared Double field.");
        }

        private static bool ReadBoolean(ReadOnlySpan<byte> json)
        {
            if (json.SequenceEqual("true"u8))
                return true;
            if (json.SequenceEqual("false"u8))
                return false;
            throw new JsonException("JSON value cannot be represented by the declared Boolean field.");
        }

        private T ReadNull<T>(int slot)
        {
            if (_owner._nullable[slot])
                return default!;
            throw new JsonException($"JSON source field at query slot {slot} returned null for a non-nullable declared type.");
        }
    }
}
