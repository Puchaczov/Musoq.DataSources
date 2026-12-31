#nullable enable

using System;
using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.Schema;
using Musoq.DataSources.Structured;

namespace Musoq.DataSources.SeparatedValues.Components.Execution;

internal sealed class SeparatedValuesQueryProjectionPlan
{
    private readonly SeparatedValuesQueryFieldMapping[] _diagnostics;
    private readonly SeparatedValuesQuerySlotBinding[] _slotBindings;
    private readonly SeparatedValuesEnumPlan?[] _enumPlans;

    private SeparatedValuesQueryProjectionPlan(
        string sourcePath,
        string fingerprint,
        int[] sourceOrdinals,
        SeparatedValuesQueryFieldMapping[] diagnostics,
        SeparatedValuesQuerySlotBinding[] slotBindings,
        SeparatedValuesEnumPlan?[] enumPlans)
    {
        SourcePath = sourcePath;
        Fingerprint = fingerprint;
        SourceOrdinals = sourceOrdinals;
        _diagnostics = diagnostics;
        _slotBindings = slotBindings;
        HasSingleString = slotBindings.Count(static binding => binding.Conversion == SeparatedValuesConversion.String) == 1;
        _enumPlans = enumPlans;
    }

    public StructuredComputedLayout? Computed { get; private init; }

    public string SourcePath { get; }

    public string Fingerprint { get; }

    public int[] SourceOrdinals { get; }

    public bool HasSingleString { get; }

    public bool HasOutputColumns => _slotBindings.Length > 0;

    public int SlotCount => _slotBindings.Length;

    public static SeparatedValuesQueryProjectionPlan Create(
        SeparatedValuesSourceContract contract,
        SeparatedValuesQueryShapeMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(mapping);

        var captureBindings = mapping.Fields
            .ToArray();
        SortByPhysicalSourceOrdinal(captureBindings);
        var slotBindings = new SeparatedValuesQuerySlotBinding[mapping.Fields.Length];
        var diagnostics = new SeparatedValuesQueryFieldMapping[mapping.Fields.Length];
        var enumPlans = new SeparatedValuesEnumPlan?[mapping.Fields.Length];
        var sourceOrdinals = new int[mapping.Fields.Length];
        var assignedSlots = new bool[mapping.Fields.Length];
        for (var captureIndex = 0; captureIndex < captureBindings.Length; captureIndex++)
        {
            var field = captureBindings[captureIndex];
            if ((uint)field.Slot >= (uint)slotBindings.Length)
            {
                throw new InvalidOperationException(
                    $"Separated-values source '{contract.Snapshot.Identity.CanonicalPath}' query shape " +
                    $"'{mapping.Fingerprint}' contains out-of-range slot {field.Slot}.");
            }

            if (assignedSlots[field.Slot])
            {
                throw new InvalidOperationException(
                    $"Separated-values source '{contract.Snapshot.Identity.CanonicalPath}' query shape " +
                    $"'{mapping.Fingerprint}' contains duplicate slot {field.Slot}.");
            }

            assignedSlots[field.Slot] = true;
            sourceOrdinals[captureIndex] = field.PhysicalSourceOrdinal;
            diagnostics[field.Slot] = field;
            enumPlans[field.Slot] = field.EnumPlan;
            slotBindings[field.Slot] = new SeparatedValuesQuerySlotBinding(
                captureIndex,
                field.PhysicalSourceOrdinal,
                field.Conversion,
                field.IsNullable,
                field.EnumPlan is not null ? field.Slot : -1);
        }

        for (var slot = 0; slot < assignedSlots.Length; slot++)
        {
            if (!assignedSlots[slot])
            {
                throw new InvalidOperationException(
                    $"Separated-values source '{contract.Snapshot.Identity.CanonicalPath}' query shape " +
                    $"'{mapping.Fingerprint}' does not define dense slot {slot}.");
            }
        }

        return new SeparatedValuesQueryProjectionPlan(
            contract.Snapshot.Identity.CanonicalPath,
            mapping.Fingerprint,
            sourceOrdinals,
            diagnostics,
            slotBindings,
            enumPlans) { Computed = mapping.Computed };
    }

    public bool HasStringProjectionAt(int sourceOrdinal) => Array.Exists(_slotBindings, binding => binding.PhysicalSourceOrdinal == sourceOrdinal && binding.Conversion == SeparatedValuesConversion.String);

    public bool HasProjectionAt(int sourceOrdinal)
    {
        return Array.BinarySearch(SourceOrdinals, sourceOrdinal) >= 0;
    }

    public ref readonly SeparatedValuesQuerySlotBinding GetSlotBinding(int slot)
    {
        return ref _slotBindings[slot];
    }

    public ref readonly SeparatedValuesQueryFieldMapping GetDiagnostic(int slot)
    {
        return ref _diagnostics[slot];
    }

    public SeparatedValuesEnumPlan? GetEnumPlan(int slot)
    {
        return _enumPlans[slot];
    }

    private static void SortByPhysicalSourceOrdinal(SeparatedValuesQueryFieldMapping[] bindings)
    {
        for (var index = 1; index < bindings.Length; index++)
        {
            var current = bindings[index];
            var insertion = index;
            while (insertion > 0 &&
                   bindings[insertion - 1].PhysicalSourceOrdinal > current.PhysicalSourceOrdinal)
            {
                bindings[insertion] = bindings[insertion - 1];
                insertion--;
            }

            bindings[insertion] = current;
        }
    }
}

internal readonly record struct SeparatedValuesQuerySlotBinding(
    int CaptureIndex,
    int PhysicalSourceOrdinal,
    SeparatedValuesConversion Conversion,
    bool IsNullable,
    int EnumPlanIndex);

internal readonly struct SeparatedValuesQueryRowProjector<TRow, TMaterializer>
    : ISeparatedValuesRowProjector<TRow>
    where TMaterializer : struct, IQueryRowMaterializer<TRow>
{
    private readonly SeparatedValuesPhysicalFieldTraversal _fields;
    private readonly SeparatedValuesQueryProjectionPlan _projection;
    private readonly StructuredComputedPlan<SeparatedValuesFieldReader>? _computed;

    public SeparatedValuesQueryRowProjector(
        SeparatedValuesPhysicalFieldTraversal fields,
        SeparatedValuesQueryProjectionPlan projection)
    {
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _projection = projection ?? throw new ArgumentNullException(nameof(projection));
        _computed = projection.Computed is { } layout ? new StructuredComputedPlan<SeparatedValuesFieldReader>(layout) : null;
    }

    public bool SupportsPlainFields => _computed is null &&
                                       ReferenceEquals(_fields.Culture, CultureInfo.InvariantCulture);

    public TRow MaterializePlain(ReadOnlySpan<byte> bytes, ReadOnlySpan<int> starts, long rowNumber)
    {
        _fields.RecordMaterializedRow();
        var reader = new PlainFieldReader(bytes, starts, _fields, _projection, rowNumber);
        return TMaterializer.Materialize(ref reader);
    }

    private ref struct PlainFieldReader(
        ReadOnlySpan<byte> record, ReadOnlySpan<int> offsets, SeparatedValuesPhysicalFieldTraversal fields,
        SeparatedValuesQueryProjectionPlan projection, long rowNumber) : IQuerySourceFieldReader
    {
        private readonly ReadOnlySpan<byte> _bytes = record;
        private readonly ReadOnlySpan<int> _starts = offsets;

        public T Read<T>(int slot)
        {
            if ((uint)slot >= (uint)projection.SlotCount)
                return ReadFallback<T>(slot);

            ref readonly var binding = ref projection.GetSlotBinding(slot);
            var ordinal = binding.PhysicalSourceOrdinal;
            if ((uint)ordinal >= (uint)_starts.Length)
                return ReadFallback<T>(slot);
            var start = _starts[ordinal];
            var end = ordinal + 1 < _starts.Length ? _starts[ordinal + 1] - 1 : _bytes.Length;
            var encoded = _bytes[start..end];
            if (encoded.IsEmpty || !SeparatedValuesTypedValueReader.IsExact<T>(binding.Conversion, binding.IsNullable))
                return ReadFallback<T>(slot, start, encoded.Length);

            if (typeof(T) == typeof(string))
            {
                var decoded = fields.DecodedStrings is not null && fields.TryReadDecoded(ordinal, out var reused)
                    ? reused
                    : null;
                var value = fields.StringPool.GetOrAddUtf8(ordinal, encoded, decoded, out fields.StringKeyHint);
                return Unsafe.As<string, T>(ref value);
            }

            if (fields.IndexedValues is { } values && values[ordinal].CanCompare(binding.Conversion))
            {
                if (typeof(T) == typeof(decimal) || typeof(T) == typeof(decimal?))
                    return SeparatedValuesTypedValueReader.CastValue<decimal, T>(values[ordinal].Decimal, binding.IsNullable);
                if (typeof(T) == typeof(double) || typeof(T) == typeof(double?))
                    return SeparatedValuesTypedValueReader.CastValue<double, T>(values[ordinal].Double, binding.IsNullable);
                if (typeof(T) == typeof(int) || typeof(T) == typeof(int?))
                    return SeparatedValuesTypedValueReader.CastValue<int, T>(values[ordinal].Int32, binding.IsNullable);
                if (typeof(T) == typeof(long) || typeof(T) == typeof(long?))
                    return SeparatedValuesTypedValueReader.CastValue<long, T>(values[ordinal].Int64, binding.IsNullable);
                var location = SeparatedValuesFieldLocation.Unquoted(start, encoded.Length);
                location.Parsed = values[ordinal];
                return SeparatedValuesTypedValueReader.Read<T>(_bytes, in location, fields.Culture);
            }

            if (SeparatedValuesTypedValueReader.TryReadNumber<T>(encoded, out var number))
                return number;
            return ReadFallback<T>(slot, start, encoded.Length);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private T ReadFallback<T>(int slot, int start = -1, int length = 0)
        {
            var location = start < 0 ? default : SeparatedValuesFieldLocation.Unquoted(start, length);
            var reader = new SeparatedValuesFieldReader(_bytes, fields, projection, rowNumber);
            return reader.ReadAt<T>(slot, location);
        }
    }

    internal TRow Materialize(SeparatedValuesUtf8Record record, long rowNumber) =>
        Materialize(record.Bytes, rowNumber);

    public TRow Materialize(ReadOnlySpan<byte> bytes, long rowNumber)
    {
        _fields.RecordMaterializedRow();
        var reader = new SeparatedValuesFieldReader(bytes, _fields, _projection, rowNumber);
        if (_fields.DecodedStrings is null && _computed is null)
            return TMaterializer.Materialize<SeparatedValuesFieldReader>(ref reader);
        return MaterializeWithContext(ref reader);
    }

    // Keep exception handling and computed reader storage out of ordinary projections.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private TRow MaterializeWithContext(ref SeparatedValuesFieldReader reader)
    {
        try
        {
            if (_computed is null)
                return TMaterializer.Materialize<SeparatedValuesFieldReader>(ref reader);
            var computedReader = new StructuredComputedReader<SeparatedValuesFieldReader>(reader, _computed);
            return TMaterializer.Materialize(ref computedReader);
        }
        finally
        {
            _fields.DecodedStrings?.Clear();
        }
    }

    private ref struct SeparatedValuesFieldReader : IQuerySourceFieldReader
    {
        private readonly SeparatedValuesPhysicalFieldTraversal _fields;
        private readonly SeparatedValuesQueryProjectionPlan _projection;
        private readonly ReadOnlySpan<byte> _recordBytes;
        private readonly long _rowNumber;

        public SeparatedValuesFieldReader(
            ReadOnlySpan<byte> recordBytes,
            SeparatedValuesPhysicalFieldTraversal fields,
            SeparatedValuesQueryProjectionPlan projection,
            long rowNumber)
        {
            _recordBytes = recordBytes;
            _fields = fields;
            _projection = projection;
            _rowNumber = rowNumber;
        }

        public T Read<T>(int slot)
        {
            ref readonly var binding = ref GetBinding<T>(slot);
            ref readonly var location = ref _fields.GetLocation(binding.CaptureIndex);
            return ReadValue<T>(slot, binding, in location);
        }

        public T ReadAt<T>(int slot, SeparatedValuesFieldLocation location)
        {
            return ReadValue<T>(slot, GetBinding<T>(slot), in location);
        }

        private ref readonly SeparatedValuesQuerySlotBinding GetBinding<T>(int slot)
        {
            if ((uint)slot >= (uint)_projection.SlotCount)
                throw InvalidSlot(slot);
            ref readonly var binding = ref _projection.GetSlotBinding(slot);
            if (!SeparatedValuesTypedValueReader.IsExact<T>(binding.Conversion, binding.IsNullable))
                throw WrongType<T>(slot);
            return ref binding;
        }

        private T ReadValue<T>(int slot, in SeparatedValuesQuerySlotBinding binding, in SeparatedValuesFieldLocation location)
        {
            if (!location.Present || location.IsNull)
                return ReadMissing<T>(slot, binding, location.Present
                    ? "contains a null token"
                    : "is missing from the physical record");

            try
            {
                // IsExact has validated the requested CLR type. The JIT can now
                // discard string decoding entirely for value-type readers.
                if (typeof(T) == typeof(string))
                {
                    var value = ReadString(in location, binding.PhysicalSourceOrdinal);
                    return Unsafe.As<string, T>(ref value);
                }

                return SeparatedValuesTypedValueReader.Read<T>(
                    _recordBytes,
                    in location,
                    _fields.Culture);
            }
            catch (Exception exception) when (exception is FormatException or OverflowException)
            {
                throw ConversionError<T>(slot, exception);
            }
        }

        private string ReadString(in SeparatedValuesFieldLocation location, int ordinal)
        {
            string? decoded = null;
            if (_fields.DecodedStrings is not null && _fields.TryReadDecoded(ordinal, out var reused))
                decoded = reused;
            if (location.NeedsUnescaping)
                return decoded ?? location.CreateField(_recordBytes).Decode(
                    _fields.StringPool, ordinal, out _fields.StringKeyHint);
            var encoded = location.GetEncodedValue(_recordBytes);
            if (_fields.StringPool.IsDisabled)
            {
                _fields.StringKeyHint = -1;
                return decoded ?? Encoding.UTF8.GetString(encoded);
            }

            return _fields.StringPool.GetOrAddUtf8(ordinal, encoded, decoded, out _fields.StringKeyHint);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private InvalidOperationException InvalidSlot(int slot) =>
            CreateShapeError($"requested out-of-range slot {slot}");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private InvalidOperationException WrongType<T>(int slot)
        {
            ref readonly var diagnostic = ref _projection.GetDiagnostic(slot);
            return CreateShapeError(
                $"slot {slot} ('{diagnostic.Name}') requested '{typeof(T)}' instead of '{diagnostic.FieldType}'");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private FormatException ConversionError<T>(int slot, Exception exception)
        {
            ref readonly var diagnostic = ref _projection.GetDiagnostic(slot);
            ref readonly var binding = ref _projection.GetSlotBinding(slot);
            return SeparatedValuesFieldConversionFailure.Create(
                $"Separated-values row {_rowNumber:N0} column '{diagnostic.Name}' " +
                $"cannot be converted as {binding.Conversion}.",
                _rowNumber,
                binding.PhysicalSourceOrdinal,
                typeof(T),
                exception);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private T ReadMissing<T>(int slot, SeparatedValuesQuerySlotBinding binding, string reason)
        {
            if (binding.IsNullable)
                return default!;

            ref readonly var diagnostic = ref _projection.GetDiagnostic(slot);
            throw SeparatedValuesFieldConversionFailure.Create(
                $"Separated-values source '{_projection.SourcePath}' row {_rowNumber:N0} " +
                $"column '{diagnostic.Name}' {reason}, but query shape '{_projection.Fingerprint}' " +
                $"requires non-nullable '{diagnostic.FieldType}'.",
                _rowNumber,
                binding.PhysicalSourceOrdinal,
                typeof(T));
        }

        private InvalidOperationException CreateShapeError(string reason)
        {
            return new InvalidOperationException(
                $"Separated-values source '{_projection.SourcePath}' cannot materialize query shape " +
                $"'{_projection.Fingerprint}': {reason}.");
        }
    }
}

internal static class SeparatedValuesTypedValueReader
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsExact<T>(SeparatedValuesConversion conversion, bool isNullable)
    {
        if (conversion == SeparatedValuesConversion.String)
            return typeof(T) == typeof(string);

        if (typeof(T) == typeof(bool)) return conversion == SeparatedValuesConversion.Boolean && !isNullable;
        if (typeof(T) == typeof(bool?)) return conversion == SeparatedValuesConversion.Boolean && isNullable;
        if (typeof(T) == typeof(byte)) return conversion == SeparatedValuesConversion.Byte && !isNullable;
        if (typeof(T) == typeof(byte?)) return conversion == SeparatedValuesConversion.Byte && isNullable;
        if (typeof(T) == typeof(sbyte)) return conversion == SeparatedValuesConversion.SByte && !isNullable;
        if (typeof(T) == typeof(sbyte?)) return conversion == SeparatedValuesConversion.SByte && isNullable;
        if (typeof(T) == typeof(short)) return conversion == SeparatedValuesConversion.Int16 && !isNullable;
        if (typeof(T) == typeof(short?)) return conversion == SeparatedValuesConversion.Int16 && isNullable;
        if (typeof(T) == typeof(int)) return conversion == SeparatedValuesConversion.Int32 && !isNullable;
        if (typeof(T) == typeof(int?)) return conversion == SeparatedValuesConversion.Int32 && isNullable;
        if (typeof(T) == typeof(long)) return conversion == SeparatedValuesConversion.Int64 && !isNullable;
        if (typeof(T) == typeof(long?)) return conversion == SeparatedValuesConversion.Int64 && isNullable;
        if (typeof(T) == typeof(ushort)) return conversion == SeparatedValuesConversion.UInt16 && !isNullable;
        if (typeof(T) == typeof(ushort?)) return conversion == SeparatedValuesConversion.UInt16 && isNullable;
        if (typeof(T) == typeof(uint)) return conversion == SeparatedValuesConversion.UInt32 && !isNullable;
        if (typeof(T) == typeof(uint?)) return conversion == SeparatedValuesConversion.UInt32 && isNullable;
        if (typeof(T) == typeof(ulong)) return conversion == SeparatedValuesConversion.UInt64 && !isNullable;
        if (typeof(T) == typeof(ulong?)) return conversion == SeparatedValuesConversion.UInt64 && isNullable;
        if (typeof(T) == typeof(decimal)) return conversion == SeparatedValuesConversion.Decimal && !isNullable;
        if (typeof(T) == typeof(decimal?)) return conversion == SeparatedValuesConversion.Decimal && isNullable;
        if (typeof(T) == typeof(float)) return conversion == SeparatedValuesConversion.Single && !isNullable;
        if (typeof(T) == typeof(float?)) return conversion == SeparatedValuesConversion.Single && isNullable;
        if (typeof(T) == typeof(double)) return conversion == SeparatedValuesConversion.Double && !isNullable;
        if (typeof(T) == typeof(double?)) return conversion == SeparatedValuesConversion.Double && isNullable;
        if (typeof(T) == typeof(char)) return conversion == SeparatedValuesConversion.Character && !isNullable;
        if (typeof(T) == typeof(char?)) return conversion == SeparatedValuesConversion.Character && isNullable;
        if (typeof(T) == typeof(DateTime)) return conversion == SeparatedValuesConversion.DateTime && !isNullable;
        if (typeof(T) == typeof(DateTime?)) return conversion == SeparatedValuesConversion.DateTime && isNullable;
        if (typeof(T) == typeof(DateTimeOffset)) return conversion == SeparatedValuesConversion.DateTimeOffset && !isNullable;
        if (typeof(T) == typeof(DateTimeOffset?)) return conversion == SeparatedValuesConversion.DateTimeOffset && isNullable;
        if (typeof(T) == typeof(TimeSpan)) return conversion == SeparatedValuesConversion.TimeSpan && !isNullable;
        if (typeof(T) == typeof(TimeSpan?)) return conversion == SeparatedValuesConversion.TimeSpan && isNullable;
        if (typeof(T) == typeof(Guid)) return conversion == SeparatedValuesConversion.Guid && !isNullable;
        if (typeof(T) == typeof(Guid?)) return conversion == SeparatedValuesConversion.Guid && isNullable;
        if (typeof(T) == typeof(DateOnly)) return conversion == SeparatedValuesConversion.DateOnly && !isNullable;
        if (typeof(T) == typeof(DateOnly?)) return conversion == SeparatedValuesConversion.DateOnly && isNullable;
        if (typeof(T) == typeof(TimeOnly)) return conversion == SeparatedValuesConversion.TimeOnly && !isNullable;
        return typeof(T) == typeof(TimeOnly?) && conversion == SeparatedValuesConversion.TimeOnly && isNullable;
    }

    // Only plain invariant fields enter here. The regular reader handles conversion errors,
    // localized fields and types without a direct UTF-8 conversion.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNumber<T>(ReadOnlySpan<byte> encoded, out T value)
    {
        value = default!;
        if (typeof(T) == typeof(decimal) || typeof(T) == typeof(decimal?))
        {
            if (!SeparatedValuesDecimalParser.TryParse(encoded, out var number))
                return false;
            value = CastValue<decimal, T>(number, typeof(T) == typeof(decimal?));
        }
        else if (typeof(T) == typeof(int) || typeof(T) == typeof(int?))
        {
            if (!Utf8Parser.TryParse(encoded, out int number, out var consumed) || consumed != encoded.Length)
                return false;
            value = CastValue<int, T>(number, typeof(T) == typeof(int?));
        }
        else if (typeof(T) == typeof(long) || typeof(T) == typeof(long?))
        {
            if (!Utf8Parser.TryParse(encoded, out long number, out var consumed) || consumed != encoded.Length)
                return false;
            value = CastValue<long, T>(number, typeof(T) == typeof(long?));
        }
        else if (typeof(T) == typeof(double) || typeof(T) == typeof(double?))
        {
            if (!SeparatedValuesDecimalParser.TryParseFiniteDouble(encoded, out var number))
                return false;
            value = CastValue<double, T>(number, typeof(T) == typeof(double?));
        }
        else if (typeof(T) == typeof(float) || typeof(T) == typeof(float?))
        {
            if (!Utf8Parser.TryParse(encoded, out float number, out var consumed) ||
                consumed != encoded.Length || !float.IsFinite(number))
                return false;
            value = CastValue<float, T>(number, typeof(T) == typeof(float?));
        }
        else
            return false;
        return true;
    }

    public static T Read<T>(
        ReadOnlySpan<byte> recordBytes,
        in SeparatedValuesFieldLocation location,
        IFormatProvider culture)
    {
        var parsed = location.Parsed;
        if (typeof(T) == typeof(decimal) || typeof(T) == typeof(decimal?))
        {
            decimal value;
            if (parsed.CanCompare(SeparatedValuesConversion.Decimal))
                value = parsed.Decimal;
            else if (!location.NeedsUnescaping && ReferenceEquals(culture, CultureInfo.InvariantCulture))
            {
                if (!SeparatedValuesDecimalParser.TryParse(location.GetEncodedValue(recordBytes), out value))
                    throw new FormatException();
            }
            else
                value = ParseLocalizedDecimal(location.CreateField(recordBytes), culture);
            return CastValue<decimal, T>(value, typeof(T) == typeof(decimal?));
        }

        var field = location.CreateField(recordBytes);

        if (typeof(T) == typeof(bool) || typeof(T) == typeof(bool?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Boolean)
                ? parsed.Boolean
                : ParseBoolean(field);
            return CastValue<bool, T>(value, typeof(T) == typeof(bool?));
        }
        if (typeof(T) == typeof(byte) || typeof(T) == typeof(byte?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Byte) ? parsed.Byte : ParseByte(field);
            return CastValue<byte, T>(value, typeof(T) == typeof(byte?));
        }
        if (typeof(T) == typeof(sbyte) || typeof(T) == typeof(sbyte?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.SByte) ? parsed.SByte : ParseSByte(field);
            return CastValue<sbyte, T>(value, typeof(T) == typeof(sbyte?));
        }
        if (typeof(T) == typeof(short) || typeof(T) == typeof(short?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Int16) ? parsed.Int16 : ParseInt16(field);
            return CastValue<short, T>(value, typeof(T) == typeof(short?));
        }
        if (typeof(T) == typeof(int) || typeof(T) == typeof(int?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Int32) ? parsed.Int32 : ParseInt32(field);
            return CastValue<int, T>(value, typeof(T) == typeof(int?));
        }
        if (typeof(T) == typeof(long) || typeof(T) == typeof(long?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Int64) ? parsed.Int64 : ParseInt64(field);
            return CastValue<long, T>(value, typeof(T) == typeof(long?));
        }
        if (typeof(T) == typeof(ushort) || typeof(T) == typeof(ushort?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.UInt16) ? parsed.UInt16 : ParseUInt16(field);
            return CastValue<ushort, T>(value, typeof(T) == typeof(ushort?));
        }
        if (typeof(T) == typeof(uint) || typeof(T) == typeof(uint?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.UInt32) ? parsed.UInt32 : ParseUInt32(field);
            return CastValue<uint, T>(value, typeof(T) == typeof(uint?));
        }
        if (typeof(T) == typeof(ulong) || typeof(T) == typeof(ulong?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.UInt64) ? parsed.UInt64 : ParseUInt64(field);
            return CastValue<ulong, T>(value, typeof(T) == typeof(ulong?));
        }
        if (typeof(T) == typeof(float) || typeof(T) == typeof(float?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Single) ? parsed.Single : ParseSingle(field);
            return CastValue<float, T>(value, typeof(T) == typeof(float?));
        }
        if (typeof(T) == typeof(double) || typeof(T) == typeof(double?))
        {
            var value = parsed.CanCompare(SeparatedValuesConversion.Double) ? parsed.Double : ParseDouble(field);
            return CastValue<double, T>(value, typeof(T) == typeof(double?));
        }
        if (typeof(T) == typeof(char) || typeof(T) == typeof(char?))
            return CastValue<char, T>(ParseCharacter(field), typeof(T) == typeof(char?));
        if (typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTime?))
            return CastValue<DateTime, T>(ParseDateTime(field, culture), typeof(T) == typeof(DateTime?));
        if (typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(DateTimeOffset?))
        {
            return CastValue<DateTimeOffset, T>(
                ParseDateTimeOffset(field, culture),
                typeof(T) == typeof(DateTimeOffset?));
        }
        if (typeof(T) == typeof(TimeSpan) || typeof(T) == typeof(TimeSpan?))
            return CastValue<TimeSpan, T>(ParseTimeSpan(field, culture), typeof(T) == typeof(TimeSpan?));
        if (typeof(T) == typeof(Guid) || typeof(T) == typeof(Guid?))
            return CastValue<Guid, T>(ParseGuid(field), typeof(T) == typeof(Guid?));
        if (typeof(T) == typeof(DateOnly) || typeof(T) == typeof(DateOnly?))
            return CastValue<DateOnly, T>(ParseDateOnly(field, culture), typeof(T) == typeof(DateOnly?));
        if (typeof(T) == typeof(TimeOnly) || typeof(T) == typeof(TimeOnly?))
            return CastValue<TimeOnly, T>(ParseTimeOnly(field, culture), typeof(T) == typeof(TimeOnly?));

        throw new InvalidOperationException(
            $"Separated-values query field type '{typeof(T)}' is not supported.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Cast<TValue, T>(TValue value)
    {
        return Unsafe.As<TValue, T>(ref value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T CastValue<TValue, T>(TValue value, bool nullable)
        where TValue : struct
    {
        if (!nullable)
            return Cast<TValue, T>(value);

        TValue? nullableValue = value;
        return Cast<TValue?, T>(nullableValue);
    }

    private static bool ParseBoolean(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out bool value) ? value : throw new FormatException();

    private static byte ParseByte(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out byte value) ? value : throw new FormatException();

    private static sbyte ParseSByte(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out sbyte value) ? value : throw new FormatException();

    private static short ParseInt16(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out short value) ? value : throw new FormatException();

    private static int ParseInt32(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out int value) ? value : throw new FormatException();

    private static long ParseInt64(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out long value) ? value : throw new FormatException();

    private static ushort ParseUInt16(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out ushort value) ? value : throw new FormatException();

    private static uint ParseUInt32(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out uint value) ? value : throw new FormatException();

    private static ulong ParseUInt64(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out ulong value) ? value : throw new FormatException();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static decimal ParseLocalizedDecimal(SeparatedValuesUtf8Field field, IFormatProvider culture)
    {
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return decimal.TryParse(decoded.Chars, NumberStyles.Number, culture, out var value)
            ? value
            : throw new FormatException();
    }

    private static float ParseSingle(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out float value) ? value : throw new FormatException();

    private static double ParseDouble(SeparatedValuesUtf8Field field) =>
        SeparatedValuesValueConverter.TryParse(field, out double value) ? value : throw new FormatException();

    private static char ParseCharacter(SeparatedValuesUtf8Field field)
    {
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return decoded.Chars.Length == 1 ? decoded.Chars[0] : throw new FormatException();
    }

    // Date keys in the exact ISO calendar format need neither transcoding nor
    // culture-specific tokenization. All other inputs use the usual parser.
    private static bool TryReadCalendarDate(SeparatedValuesUtf8Field field, IFormatProvider culture, out DateTime date)
    {
        date = default;
        var bytes = field.EncodedValue;
        if (!ReferenceEquals(culture, CultureInfo.InvariantCulture) || field.NeedsUnescaping ||
            bytes.Length != 10 || bytes[4] != '-' || bytes[7] != '-')
            return false;

        var century = ReadPair(bytes[0], bytes[1]);
        var suffix = ReadPair(bytes[2], bytes[3]);
        var month = ReadPair(bytes[5], bytes[6]);
        var day = ReadPair(bytes[8], bytes[9]);
        var year = century * 100 + suffix;
        if (century < 0 || suffix < 0 || year == 0 || month is < 1 or > 12 ||
            day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        date = new DateTime(year, month, day);
        return true;

        static int ReadPair(byte high, byte low)
        {
            var tens = high - '0';
            var ones = low - '0';
            return (uint)tens <= 9 && (uint)ones <= 9 ? tens * 10 + ones : -1;
        }
    }

    private static DateTime ParseDateTime(SeparatedValuesUtf8Field field, IFormatProvider culture)
    {
        if (TryReadCalendarDate(field, culture, out var date))
            return date;
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return DateTime.TryParse(decoded.Chars, culture, DateTimeStyles.None, out var value)
            ? value
            : throw new FormatException();
    }

    private static DateTimeOffset ParseDateTimeOffset(SeparatedValuesUtf8Field field, IFormatProvider culture)
    {
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return DateTimeOffset.TryParse(decoded.Chars, culture, DateTimeStyles.None, out var value)
            ? value
            : throw new FormatException();
    }

    private static TimeSpan ParseTimeSpan(SeparatedValuesUtf8Field field, IFormatProvider culture)
    {
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return TimeSpan.TryParse(decoded.Chars, culture, out var value) ? value : throw new FormatException();
    }

    private static Guid ParseGuid(SeparatedValuesUtf8Field field)
    {
        if (!field.NeedsUnescaping && Guid.TryParse(field.EncodedValue, out var utf8Value))
            return utf8Value;

        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return Guid.TryParse(decoded.Chars, out var value) ? value : throw new FormatException();
    }

    private static DateOnly ParseDateOnly(SeparatedValuesUtf8Field field, IFormatProvider culture)
    {
        if (TryReadCalendarDate(field, culture, out var date))
            return DateOnly.FromDateTime(date);
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return DateOnly.TryParse(decoded.Chars, culture, DateTimeStyles.None, out var value)
            ? value
            : throw new FormatException();
    }

    private static TimeOnly ParseTimeOnly(SeparatedValuesUtf8Field field, IFormatProvider culture)
    {
        using var decoded = new SeparatedValuesDecodedCharBuffer(field);
        return TimeOnly.TryParse(decoded.Chars, culture, DateTimeStyles.None, out var value)
            ? value
            : throw new FormatException();
    }
}

internal ref struct SeparatedValuesDecodedCharBuffer
{
    private byte[]? _rentedBytes;
    private char[]? _rentedChars;

    public SeparatedValuesDecodedCharBuffer(SeparatedValuesUtf8Field field)
    {
        _rentedBytes = null;
        _rentedChars = null;
        Chars = default;
        ReadOnlySpan<byte> bytes = field.EncodedValue;
        if (field.NeedsUnescaping)
        {
            _rentedBytes = ArrayPool<byte>.Shared.Rent(Math.Max(1, bytes.Length));
            var written = field.Unescape(_rentedBytes);
            bytes = _rentedBytes.AsSpan(0, written);
        }

        var charCount = Encoding.UTF8.GetCharCount(bytes);
        _rentedChars = ArrayPool<char>.Shared.Rent(Math.Max(1, charCount));
        var charsWritten = Encoding.UTF8.GetChars(bytes, _rentedChars);
        Chars = _rentedChars.AsSpan(0, charsWritten);
    }

    public ReadOnlySpan<char> Chars { get; private set; }

    public void Dispose()
    {
        Chars = default;
        if (_rentedBytes is not null)
        {
            ArrayPool<byte>.Shared.Return(_rentedBytes);
            _rentedBytes = null;
        }

        if (_rentedChars is not null)
        {
            ArrayPool<char>.Shared.Return(_rentedChars);
            _rentedChars = null;
        }
    }

}

internal readonly record struct SeparatedValuesQueryOutputMemoryEstimator(
    long PerRowCarrierBytes,
    int StringFieldCount)
{
    private const long ClassHeaderBytes = 16;
    private const long ListReferenceBytes = 8;
    private const long ResultOverheadBytes = 256;
    private const long StringHeaderBytes = 24;

    public static SeparatedValuesQueryOutputMemoryEstimator Create<TRow>(QueryRowShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        var stringFields = 0;
        long classPayloadBytes = 0;
        foreach (var field in shape.Fields)
        {
            if (field.FieldType == typeof(string))
                stringFields++;
            classPayloadBytes = SaturatingAdd(classPayloadBytes, EstimateFieldStorage(field.FieldType));
        }

        var perRowCarrierBytes = typeof(TRow).IsValueType
            ? AlignToEight(Unsafe.SizeOf<TRow>())
            : SaturatingAdd(
                ListReferenceBytes,
                AlignToEight(SaturatingAdd(ClassHeaderBytes, classPayloadBytes)));
        perRowCarrierBytes = SaturatingAdd(
            perRowCarrierBytes,
            SaturatingMultiply(stringFields, StringHeaderBytes));
        return new SeparatedValuesQueryOutputMemoryEstimator(perRowCarrierBytes, stringFields);
    }

    public long Estimate(long rowCount, long encodedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentOutOfRangeException.ThrowIfNegative(encodedBytes);
        var estimate = SaturatingAdd(
            ResultOverheadBytes,
            SaturatingMultiply(rowCount, PerRowCarrierBytes));
        return StringFieldCount == 0
            ? estimate
            : SaturatingAdd(estimate, SaturatingMultiply(encodedBytes, 2));
    }

    private static long EstimateFieldStorage(Type type)
    {
        if (!type.IsValueType)
            return IntPtr.Size;

        var nullableType = Nullable.GetUnderlyingType(type);
        var valueType = nullableType ?? type;
        long bytes = valueType == typeof(bool) || valueType == typeof(byte) || valueType == typeof(sbyte)
            ? 1
            : valueType == typeof(char) || valueType == typeof(short) || valueType == typeof(ushort)
                ? 2
                : valueType == typeof(int) || valueType == typeof(uint) || valueType == typeof(float) ||
                  valueType == typeof(DateOnly)
                    ? 4
                    : valueType == typeof(decimal) || valueType == typeof(Guid)
                        ? 16
                        : 8;
        return nullableType is null ? bytes : SaturatingAdd(bytes, 8);
    }

    private static long AlignToEight(long value)
    {
        return value >= long.MaxValue - 7 ? long.MaxValue : (value + 7) & ~7L;
    }

    private static long SaturatingAdd(long left, long right)
    {
        return left > long.MaxValue - right ? long.MaxValue : left + right;
    }

    private static long SaturatingMultiply(long left, long right)
    {
        if (left == 0 || right == 0)
            return 0;
        return left > long.MaxValue / right ? long.MaxValue : left * right;
    }
}
