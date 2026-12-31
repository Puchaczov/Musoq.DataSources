#nullable enable

using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;
using Musoq.DataSources.Structured;
using Musoq.Schema.Diagnostics;

namespace Musoq.DataSources.SeparatedValues.Components.Parsing;

internal sealed class SeparatedValuesUtf8Reader : IDisposable
{
    private static readonly ReaderBufferPool Buffers = new();
    private const int SequentialInitialBufferSize = 1024 * 1024;
    private const int PartitionInitialBufferSize = 256 * 1024;
    private const int MaximumBufferSize = 256 * 1024 * 1024;
    private static readonly byte[] Utf8Bom = [0xef, 0xbb, 0xbf];

    private readonly CancellationToken _cancellationToken;
    private readonly TimeProvider _clock = TimeProvider.System;
    private readonly long _deadlineTimestamp;
    private readonly long _maximumBytesRead;
    private readonly long _rangeEndOffset;
    private readonly FileStream _stream;
    private SeparatedValuesDialect _dialect;
    private readonly byte _separator;
    private readonly int _skipLines;
    private byte[] _buffer;
    private bool _cacheInitialBuffer;
    private int _recordStart;
    private int _scanOffset;
    private int _bufferedLength;
    private long _bufferStartOffset;
    private ScanState _state;
    private bool _endOfFile;
    private bool _initialized;
    private bool _disposed;
    private bool _budgetExhausted;
    private bool _checkedPlainRange;
    private bool _useStrictFramingFastPath = true;
    private int _skippedLineCount;
    private long _bytesRead;

    public SeparatedValuesUtf8Reader(
        string path,
        byte separator,
        int skipLines = 0,
        CancellationToken cancellationToken = default)
        : this(path, separator, skipLines, SequentialInitialBufferSize, cancellationToken)
    {
    }

    public SeparatedValuesUtf8Reader(
        string path,
        byte separator,
        int skipLines,
        int initialBufferSize,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(skipLines);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(initialBufferSize);
        if (initialBufferSize > MaximumBufferSize)
            throw new ArgumentOutOfRangeException(nameof(initialBufferSize));
        if (separator is (byte)'"' or (byte)'\r' or (byte)'\n')
            throw new ArgumentOutOfRangeException(nameof(separator));

        _stream = new FileStream(
            Path.GetFullPath(path),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1,
            FileOptions.SequentialScan);
        _dialect = SeparatedValuesDialect.Strict(separator);
        _separator = separator;
        _skipLines = skipLines;
        _cancellationToken = cancellationToken;
        _rangeEndOffset = _stream.Length;
        // Whole-file scans run on short-lived query workers. For streaming
        // and partition reads keep the shared pool's ordinary lifecycle.
        _cacheInitialBuffer = _rangeEndOffset <= initialBufferSize;
        _buffer = _cacheInitialBuffer
            ? Buffers.Rent(initialBufferSize)
            : ArrayPool<byte>.Shared.Rent(initialBufferSize);
        _maximumBytesRead = long.MaxValue;
        _deadlineTimestamp = long.MaxValue;
    }

    internal SeparatedValuesUtf8Reader(
        string path,
        byte separator,
        int skipLines,
        int initialBufferSize,
        long maximumBytesRead,
        long deadlineTimestamp,
        CancellationToken cancellationToken)
        : this(path, separator, skipLines, initialBufferSize, cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytesRead);
        _maximumBytesRead = maximumBytesRead;
        _deadlineTimestamp = deadlineTimestamp;
    }

    internal SeparatedValuesUtf8Reader(
        string path,
        SeparatedValuesDialect dialect,
        int skipLines,
        int initialBufferSize,
        CancellationToken cancellationToken)
        : this(
            path,
            dialect?.Separator ?? throw new ArgumentNullException(nameof(dialect)),
            skipLines,
            initialBufferSize,
            cancellationToken)
    {
        _dialect = dialect;
    }

    internal SeparatedValuesUtf8Reader(
        string path,
        SeparatedValuesDialect dialect,
        int skipLines,
        int initialBufferSize,
        CancellationToken cancellationToken,
        bool useStrictFramingFastPath)
        : this(path, dialect, skipLines, initialBufferSize, cancellationToken)
    {
        _useStrictFramingFastPath = useStrictFramingFastPath;
    }

    internal SeparatedValuesUtf8Reader(
        string path,
        SeparatedValuesDialect dialect,
        int skipLines,
        int initialBufferSize,
        long maximumBytesRead,
        long deadlineTimestamp,
        CancellationToken cancellationToken,
        TimeProvider clock)
        : this(
            path,
            dialect?.Separator ?? throw new ArgumentNullException(nameof(dialect)),
            skipLines,
            initialBufferSize,
            maximumBytesRead,
            deadlineTimestamp,
            cancellationToken)
    {
        _dialect = dialect;
        _clock = clock;
    }

    public SeparatedValuesUtf8Reader(
        string path,
        byte separator,
        long startOffset,
        long endOffset,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(startOffset);
        if (endOffset <= startOffset)
            throw new ArgumentOutOfRangeException(nameof(endOffset));
        if (separator is (byte)'"' or (byte)'\r' or (byte)'\n')
            throw new ArgumentOutOfRangeException(nameof(separator));

        _stream = new FileStream(
            Path.GetFullPath(path),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1,
            FileOptions.SequentialScan);
        if (endOffset > _stream.Length)
            throw new ArgumentOutOfRangeException(
                nameof(endOffset),
                endOffset,
                $"The requested range ends at {endOffset}, but the current file length is {_stream.Length}.");

        _stream.Position = startOffset;
        _dialect = SeparatedValuesDialect.Strict(separator);
        _separator = separator;
        _skipLines = 0;
        _cancellationToken = cancellationToken;
        _rangeEndOffset = endOffset;
        _buffer = ArrayPool<byte>.Shared.Rent(PartitionInitialBufferSize);
        _bufferStartOffset = startOffset;
        _initialized = true;
        _maximumBytesRead = long.MaxValue;
        _deadlineTimestamp = long.MaxValue;
    }

    internal SeparatedValuesUtf8Reader(
        string path,
        SeparatedValuesDialect dialect,
        long startOffset,
        long endOffset,
        CancellationToken cancellationToken = default)
        : this(
            path,
            dialect?.Separator ?? throw new ArgumentNullException(nameof(dialect)),
            startOffset,
            endOffset,
            cancellationToken)
    {
        _dialect = dialect;
    }

    internal SeparatedValuesUtf8Reader(
        string path,
        SeparatedValuesDialect dialect,
        long startOffset,
        long endOffset,
        CancellationToken cancellationToken,
        bool useStrictFramingFastPath)
        : this(path, dialect, startOffset, endOffset, cancellationToken)
    {
        _useStrictFramingFastPath = useStrictFramingFastPath;
    }

    internal bool HasPlainBuffer { get; private set; }

    public long BytesRead => _bytesRead;

    public bool BudgetExhausted => _budgetExhausted;

    internal bool DeadlineElapsed => _deadlineTimestamp != long.MaxValue && _clock.GetTimestamp() >= _deadlineTimestamp;

    public int SkippedLineCount => _skippedLineCount;

    public long NextRecordOffset
    {
        get
        {
            Initialize();
            return _bufferStartOffset + _recordStart;
        }
    }

    public void Prepare()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        Initialize();
    }

    internal void EnsureBufferedFingerprintMatches(StructuredFileIdentity identity)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_bufferStartOffset != 0 || _rangeEndOffset != identity.Length)
        {
            throw new InvalidOperationException(
                "A structured-source fingerprint can only be validated from a full-file reader.");
        }

        Initialize();
        while (!_endOfFile && !_budgetExhausted)
            FillBuffer();
        if (_budgetExhausted || _bufferedLength != identity.Length)
        {
            throw new InvalidOperationException(
                "The full structured source did not fit in the fingerprint-validation buffer.");
        }

        var fingerprint = StructuredFileIdentity.ComputeFingerprint(_buffer.AsSpan(0, _bufferedLength));
        if (fingerprint != identity.Fingerprint)
        {
            throw new StructuredSchemaDriftException(
                identity.CanonicalPath,
                "the file identity changed after planning");
        }

        // Prove the whole remaining region is plain before skipping per-record
        // validation. An invalid suffix must still fail only when it is reached.
        var remaining = _buffer.AsSpan(_recordStart, _bufferedLength - _recordStart);
        HasPlainBuffer = _useStrictFramingFastPath && _dialect.IsStrict &&
                       _state == ScanState.FieldStart && _scanOffset == _recordStart &&
                       _bufferedLength <= _dialect.MaximumRecordBytes &&
                       !remaining.Contains((byte)'"') && System.Text.Unicode.Utf8.IsValid(remaining);
    }

    // Only borrow complete LF-terminated records, starting at a known record boundary.
    // A refill can split a code point, quoted field or CRLF. On any uncertainty leave
    // the cursor untouched so TryRead reports errors at the original record and offset.
    internal ReadOnlySpan<byte> ReadPlainRange(out long offset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        offset = _bufferStartOffset + _recordStart;
        if (_checkedPlainRange || !_initialized || !_useStrictFramingFastPath || !_dialect.IsStrict ||
            _state != ScanState.FieldStart || _scanOffset != _recordStart)
            return default;

        _checkedPlainRange = true;
        var remaining = _buffer.AsSpan(_recordStart, _bufferedLength - _recordStart);
        var bytes = remaining[..(remaining.LastIndexOf((byte)'\n') + 1)];
        if (bytes.IsEmpty || bytes.IndexOfAny((byte)'"', (byte)'\r') >= 0 ||
            !System.Text.Unicode.Utf8.IsValid(bytes))
            return default;

        _recordStart += bytes.Length;
        _scanOffset = _recordStart;
        return bytes;
    }

    internal bool TryReadPlain(out SeparatedValuesUtf8Record record)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        if (HasPlainBuffer)
        {
            var start = _recordStart;
            var bytes = _buffer.AsSpan(start, _bufferedLength - start);
            var length = bytes.IndexOfAny((byte)'\r', (byte)'\n');
            if (length > 0 && (bytes[length] == (byte)'\n' ||
                               length + 1 < bytes.Length && bytes[length + 1] == (byte)'\n'))
            {
                _scanOffset = start + length + (bytes[length] == (byte)'\r' ? 2 : 1);
                _recordStart = _scanOffset;
                record = new SeparatedValuesUtf8Record(
                    bytes[..length], _separator, start, _recordStart, _dialect, knownUnquoted: true);
                return true;
            }
        }

        return TryRead(out record);
    }

    public bool TryRead(out SeparatedValuesUtf8Record record)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        Initialize();

        while (true)
        {
            if (_state == ScanState.FieldStart && _recordStart == _scanOffset && TrySkipComment())
            {
                if (_budgetExhausted)
                {
                    record = default;
                    return false;
                }
                continue;
            }

            if (_useStrictFramingFastPath &&
                _dialect.IsStrict &&
                _state is ScanState.FieldStart or ScanState.Unquoted)
            {
                var scannedFromStart = _scanOffset == _recordStart;
                var remaining = _buffer.AsSpan(_scanOffset, _bufferedLength - _scanOffset);
                var relativeSpecial = remaining.IndexOfAny((byte)'"', (byte)'\r', (byte)'\n');
                if (relativeSpecial < 0)
                {
                    _scanOffset = _bufferedLength;
                }
                else
                {
                    _scanOffset += relativeSpecial;
                    var special = _buffer[_scanOffset];
                    if (special == (byte)'"')
                    {
                        if (_scanOffset != _recordStart && _buffer[_scanOffset - 1] != _separator)
                            throw InvalidData("A quote may only appear at the beginning of a field.");

                        _state = ScanState.Quoted;
                        _scanOffset++;
                        continue;
                    }

                    if (TryCompleteRecord(special, out record, scannedFromStart))
                        return true;
                    if (_budgetExhausted)
                        return false;
                    continue;
                }
            }

            while (_scanOffset < _bufferedLength)
            {
                var value = _buffer[_scanOffset];

                switch (_state)
                {
                    case ScanState.FieldStart:
                        if (_dialect.WhitespaceMode == SeparatedValuesWhitespaceMode.Trim &&
                            value is (byte)' ' or (byte)'\t')
                        {
                            _scanOffset++;
                            continue;
                        }

                        if (_dialect.Quote.HasValue && value == _dialect.Quote.Value)
                        {
                            _state = ScanState.Quoted;
                            _scanOffset++;
                            continue;
                        }

                        if (value == _separator)
                        {
                            _scanOffset++;
                            continue;
                        }

                        if (value is (byte)'\n' or (byte)'\r')
                            break;

                        _state = ScanState.Unquoted;
                        _scanOffset++;
                        continue;

                    case ScanState.Unquoted:
                        if (value == _separator)
                        {
                            _state = ScanState.FieldStart;
                            _scanOffset++;
                            continue;
                        }

                        if (_dialect.Quote.HasValue && value == _dialect.Quote.Value)
                            throw InvalidData("A quote may only appear at the beginning of a field.");

                        if (value is (byte)'\n' or (byte)'\r')
                            break;

                        _scanOffset++;
                        continue;

                    case ScanState.Quoted:
                        if (_useStrictFramingFastPath)
                        {
                            var special = _dialect.IndexOfQuotedSpecial(
                                _buffer.AsSpan(_scanOffset, _bufferedLength - _scanOffset));
                            if (special < 0)
                            {
                                _scanOffset = _bufferedLength;
                                continue;
                            }

                            _scanOffset += special;
                            value = _buffer[_scanOffset];
                        }

                        if (_dialect.EscapeMode == SeparatedValuesEscapeMode.Backslash &&
                            value == (byte)'\\')
                        {
                            _state = ScanState.EscapedQuoted;
                            _scanOffset++;
                            continue;
                        }

                        if (_dialect.Quote.HasValue && value == _dialect.Quote.Value)
                            _state = ScanState.AfterQuote;
                        _scanOffset++;
                        continue;

                    case ScanState.EscapedQuoted:
                        _scanOffset++;
                        _state = ScanState.Quoted;
                        continue;

                    case ScanState.AfterQuote:
                        if (_dialect.WhitespaceMode == SeparatedValuesWhitespaceMode.Trim &&
                            value is (byte)' ' or (byte)'\t')
                        {
                            _scanOffset++;
                            continue;
                        }

                        if (_dialect.EscapeMode == SeparatedValuesEscapeMode.Double &&
                            _dialect.Quote.HasValue &&
                            value == _dialect.Quote.Value)
                        {
                            _state = ScanState.Quoted;
                            _scanOffset++;
                            continue;
                        }

                        if (value == _separator)
                        {
                            _state = ScanState.FieldStart;
                            _scanOffset++;
                            continue;
                        }

                        if (value is (byte)'\n' or (byte)'\r')
                            break;

                        throw InvalidData("Only a separator or record ending may follow a closing quote.");

                    default:
                        throw new InvalidOperationException($"Unsupported separated-values scanner state '{_state}'.");
                }

                if (TryCompleteRecord(value, out record))
                    return true;
                if (_budgetExhausted)
                    return false;
                break;
            }

            // After a skipped blank record, check for a comment at the next record start.
            if (_scanOffset < _bufferedLength)
                continue;

            if (_budgetExhausted)
            {
                record = default;
                return false;
            }

            if (_endOfFile)
            {
                if (_state is ScanState.Quoted or ScanState.EscapedQuoted)
                {
                    throw new DataSourceInputException(
                        DataSourceInputFailureReason.UnterminatedQuotedField,
                        new DataSourceInputLocation(byteOffset: _bufferStartOffset + _scanOffset));
                }

                if (_recordStart == _bufferedLength)
                {
                    record = default;
                    return false;
                }

                var bytes = _buffer.AsSpan(_recordStart, _bufferedLength - _recordStart);
                if (bytes.Length > _dialect.MaximumRecordBytes)
                    throw InvalidData($"A separated-values record exceeds {_dialect.MaximumRecordBytes:N0}-byte safety limit.");
                ValidateUtf8(bytes);
                record = new SeparatedValuesUtf8Record(
                    bytes,
                    _separator,
                    _bufferStartOffset + _recordStart,
                    _bufferStartOffset + _bufferedLength,
                    _dialect);
                _recordStart = _bufferedLength;
                _scanOffset = _bufferedLength;
                _state = ScanState.FieldStart;
                return true;
            }

            FillBuffer();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stream.Dispose();
        if (_cacheInitialBuffer)
            Buffers.Return(_buffer);
        else
            ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
    }

    private void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;
        FillBuffer();
        while (_bufferedLength < Utf8Bom.Length && !_endOfFile && !_budgetExhausted)
            FillBuffer();

        if (_bufferedLength >= Utf8Bom.Length && _buffer.AsSpan(0, Utf8Bom.Length).SequenceEqual(Utf8Bom))
        {
            _recordStart = Utf8Bom.Length;
            _scanOffset = Utf8Bom.Length;
        }

        for (var line = 0; line < _skipLines && TrySkipPhysicalLine(); line++)
        {
            _skippedLineCount++;
        }
    }

    private bool TrySkipPhysicalLine()
    {
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var remaining = _buffer.AsSpan(_scanOffset, _bufferedLength - _scanOffset);
            var lineFeed = remaining.IndexOf((byte)'\n');
            var carriage = remaining.IndexOf((byte)'\r');
            var relativeTerminator = lineFeed < 0
                ? carriage
                : carriage < 0
                    ? lineFeed
                    : Math.Min(lineFeed, carriage);
            if (relativeTerminator >= 0)
            {
                var terminatorOffset = _scanOffset + relativeTerminator;
                var terminatorAbsoluteOffset = _bufferStartOffset + terminatorOffset;

                if (_buffer[terminatorOffset] == (byte)'\r' &&
                    _dialect.RecordEndingMode == SeparatedValuesRecordEndingMode.LfCrLf)
                {
                    if (terminatorOffset + 1 == _bufferedLength && !_endOfFile)
                        FillBuffer();
                    if (_budgetExhausted)
                        return false;
                    terminatorOffset = checked((int)(terminatorAbsoluteOffset - _bufferStartOffset));
                    if (terminatorOffset + 1 >= _bufferedLength ||
                        _buffer[terminatorOffset + 1] != (byte)'\n')
                        throw InvalidData("A physical preamble line contains a bare carriage return.");
                }
                else if (_buffer[terminatorOffset] == (byte)'\r' &&
                         _dialect.RecordEndingMode == SeparatedValuesRecordEndingMode.Any)
                {
                    if (terminatorOffset + 1 == _bufferedLength && !_endOfFile)
                        FillBuffer();
                }

                terminatorOffset = checked((int)(terminatorAbsoluteOffset - _bufferStartOffset));
                var contentEnd = terminatorOffset;
                if (contentEnd > _recordStart && _buffer[contentEnd - 1] == (byte)'\r')
                    contentEnd--;
                if (terminatorOffset + 1 < _bufferedLength &&
                    _buffer[terminatorOffset] == (byte)'\r' &&
                    _buffer[terminatorOffset + 1] == (byte)'\n')
                    terminatorOffset++;

                ValidateUtf8(
                    _buffer.AsSpan(_recordStart, contentEnd - _recordStart));
                _scanOffset = terminatorOffset + 1;
                _recordStart = _scanOffset;
                _state = ScanState.FieldStart;
                return true;
            }

            _scanOffset = _bufferedLength;
            if (_budgetExhausted)
                return false;

            if (_endOfFile)
            {
                if (_recordStart == _bufferedLength)
                    return false;

                ValidatePhysicalLine(_buffer.AsSpan(_recordStart, _bufferedLength - _recordStart));
                _recordStart = _bufferedLength;
                _scanOffset = _bufferedLength;
                _state = ScanState.FieldStart;
                return true;
            }

            FillBuffer();
        }
    }

    private bool TryCompleteRecord(byte terminator, out SeparatedValuesUtf8Record record, bool knownUnquoted = false)
    {
        var terminatorLength = terminator == (byte)'\n' ? 1 : GetRecordEndingLength();
        if (terminatorLength == 0)
        {
            record = default;
            return false;
        }

        var start = _recordStart;
        var length = _scanOffset - start;
        if (length > _dialect.MaximumRecordBytes)
            throw InvalidData($"A separated-values record exceeds the {_dialect.MaximumRecordBytes:N0}-byte safety limit.");
        var end = _scanOffset + terminatorLength;
        _scanOffset = end;
        _recordStart = end;
        _state = ScanState.FieldStart;

        if (length == 0 && _dialect.BlankRecordMode == SeparatedValuesBlankRecordMode.Skip)
        {
            record = default;
            return false;
        }

        var bytes = _buffer.AsSpan(start, length);
        ValidateUtf8(bytes);
        record = new SeparatedValuesUtf8Record(
            bytes,
            _separator,
            _bufferStartOffset + start,
            _bufferStartOffset + end,
            _dialect,
            knownUnquoted);
        return true;
    }

    private int GetRecordEndingLength()
    {
        if (_scanOffset + 1 == _bufferedLength && !_endOfFile)
        {
            FillBuffer();
            if (_budgetExhausted)
                return 0;
        }

        if (_scanOffset + 1 < _bufferedLength && _buffer[_scanOffset + 1] == (byte)'\n')
            return 2;
        if (_dialect.RecordEndingMode == SeparatedValuesRecordEndingMode.Any)
            return 1;
        throw InvalidData("A carriage return outside a quoted field must be followed by a line feed.");
    }

    private bool TrySkipComment()
    {
        if (_dialect.CommentPrefix.IsEmpty)
            return false;

        while (_bufferedLength - _scanOffset < _dialect.CommentPrefix.Length &&
               !_endOfFile &&
               !_budgetExhausted)
            FillBuffer();

        if (_bufferedLength - _scanOffset < _dialect.CommentPrefix.Length ||
            !_buffer.AsSpan(_scanOffset, _dialect.CommentPrefix.Length)
                .SequenceEqual(_dialect.CommentPrefix.AsSpan()))
            return false;

        var commentStartAbsoluteOffset = _bufferStartOffset + _scanOffset;
        _scanOffset += _dialect.CommentPrefix.Length;
        while (true)
        {
            var remaining = _buffer.AsSpan(_scanOffset, _bufferedLength - _scanOffset);
            var newline = remaining.IndexOf((byte)'\n');
            var carriage = remaining.IndexOf((byte)'\r');
            var terminator = newline < 0 ? carriage : carriage < 0 ? newline : Math.Min(newline, carriage);
            if (terminator >= 0)
            {
                var offset = _scanOffset + terminator;
                var terminatorAbsoluteOffset = _bufferStartOffset + offset;
                if (_buffer[offset] == (byte)'\r' &&
                    _dialect.RecordEndingMode == SeparatedValuesRecordEndingMode.LfCrLf)
                {
                    if (offset + 1 == _bufferedLength && !_endOfFile)
                        FillBuffer();
                    if (_budgetExhausted)
                        return true;
                    offset = checked((int)(terminatorAbsoluteOffset - _bufferStartOffset));
                    if (offset + 1 >= _bufferedLength || _buffer[offset + 1] != (byte)'\n')
                        throw InvalidData("A comment carriage return must be followed by a line feed.");
                }
                else if (_buffer[offset] == (byte)'\r' &&
                         _dialect.RecordEndingMode == SeparatedValuesRecordEndingMode.Any)
                {
                    if (offset + 1 == _bufferedLength && !_endOfFile)
                        FillBuffer();
                }

                offset = checked((int)(terminatorAbsoluteOffset - _bufferStartOffset));
                var commentStart = checked((int)(commentStartAbsoluteOffset - _bufferStartOffset));
                if (offset + 1 < _bufferedLength &&
                    _buffer[offset] == (byte)'\r' &&
                    _buffer[offset + 1] == (byte)'\n')
                    offset++;
                ValidateUtf8(_buffer.AsSpan(commentStart, offset - commentStart));
                _scanOffset = offset + 1;
                _recordStart = _scanOffset;
                _state = ScanState.FieldStart;
                return true;
            }

            _scanOffset = _bufferedLength;
            if (_budgetExhausted)
                return true;
            if (_endOfFile)
            {
                var commentStart = checked((int)(commentStartAbsoluteOffset - _bufferStartOffset));
                ValidateUtf8(_buffer.AsSpan(commentStart, _scanOffset - commentStart));
                _recordStart = _scanOffset;
                _state = ScanState.FieldStart;
                return true;
            }

            FillBuffer();
        }
    }

    private void FillBuffer()
    {
        if (_endOfFile)
            return;

        _checkedPlainRange = false;
        _cancellationToken.ThrowIfCancellationRequested();

        if (_bytesRead >= _maximumBytesRead || DeadlineElapsed)
        {
            _budgetExhausted = true;
            return;
        }

        if (_bufferedLength == _buffer.Length)
        {
            if (_recordStart != 0)
            {
                var consumed = _recordStart;
                var remaining = _bufferedLength - consumed;
                _buffer.AsSpan(consumed, remaining).CopyTo(_buffer);
                _recordStart = 0;
                _scanOffset -= consumed;
                _bufferedLength = remaining;
                _bufferStartOffset += consumed;
            }
            else
            {
                if (_buffer.Length >= Math.Min(
                        MaximumBufferSize,
                        Math.Min(_dialect.MaximumRecordBytes, _dialect.MaximumBufferedBytes)))
                    throw InvalidData(
                        $"A separated-values record exceeds the {_dialect.MaximumRecordBytes:N0}-byte safety limit.");

                var replacement = ArrayPool<byte>.Shared.Rent(Math.Min(_buffer.Length * 2, MaximumBufferSize));
                _buffer.AsSpan(0, _bufferedLength).CopyTo(replacement);
                ArrayPool<byte>.Shared.Return(_buffer);
                _cacheInitialBuffer = false;
                _buffer = replacement;
            }
        }

        var absoluteBufferedEnd = _bufferStartOffset + _bufferedLength;
        if (absoluteBufferedEnd >= _rangeEndOffset)
        {
            _endOfFile = true;
            return;
        }

        var capacity = _buffer.Length - _bufferedLength;
        var remainingBytes = _rangeEndOffset - absoluteBufferedEnd;
        var remainingBudget = _maximumBytesRead - _bytesRead;
        var requested = (int)Math.Min(capacity, Math.Min(remainingBytes, remainingBudget));
        if (requested <= 0)
        {
            _budgetExhausted = true;
            return;
        }
        var read = _stream.Read(_buffer, _bufferedLength, requested);
        if (read == 0)
        {
            _endOfFile = true;
            return;
        }

        _bufferedLength += read;
        _bytesRead += read;
        if (_bufferedLength - _recordStart > _dialect.MaximumRecordBytes)
            throw InvalidData($"A separated-values record exceeds the {_dialect.MaximumRecordBytes:N0}-byte safety limit.");
        if (absoluteBufferedEnd + read >= _rangeEndOffset)
            _endOfFile = true;
    }

    private InvalidDataException InvalidData(string message)
    {
        return new InvalidDataException($"{message} Byte offset: {_bufferStartOffset + _scanOffset:N0}.");
    }

    private static void ValidatePhysicalLine(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IndexOf((byte)'\r') >= 0)
            throw new InvalidDataException("A physical preamble line contains a bare carriage return.");
        ValidateUtf8(bytes);
    }

    internal static void ValidateUtf8(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var nonAscii = bytes.IndexOfAnyInRange((byte)0x80, byte.MaxValue);
            if (nonAscii < 0)
                return;

            bytes = bytes[nonAscii..];
            var status = Rune.DecodeFromUtf8(bytes, out _, out var consumed);
            if (status != OperationStatus.Done)
                throw new InvalidDataException("The separated-values source is not valid UTF-8.");
            bytes = bytes[consumed..];
        }
    }

    private enum ScanState : byte
    {
        FieldStart,
        Unquoted,
        Quoted,
        AfterQuote,
        EscapedQuoted
    }
}

internal readonly ref struct SeparatedValuesUtf8Record
{
    private readonly ReadOnlySpan<byte> _bytes;
    private readonly byte _separator;
    private readonly SeparatedValuesDialect _dialect;

    public SeparatedValuesUtf8Record(
        ReadOnlySpan<byte> bytes,
        byte separator,
        long startOffset,
        long endOffset,
        SeparatedValuesDialect? dialect = null,
        bool knownUnquoted = false)
    {
        _bytes = bytes;
        _separator = separator;
        _dialect = dialect ?? SeparatedValuesDialect.Strict(separator);
        StartOffset = startOffset;
        EndOffset = endOffset;
        KnownUnquoted = knownUnquoted;
    }

    // Only the strict framing scan of an entire record can establish this.
    // Split records, quoted fields and custom dialects retain the normal check.
    public bool KnownUnquoted { get; }

    public long StartOffset { get; }

    public long EndOffset { get; }

    public SeparatedValuesUtf8FieldEnumerator GetEnumerator()
    {
        return new SeparatedValuesUtf8FieldEnumerator(_bytes, _dialect, StartOffset);
    }

    public ReadOnlySpan<byte> Bytes => _bytes;
}

internal ref struct SeparatedValuesUtf8FieldEnumerator
{
    private readonly ReadOnlySpan<byte> _record;
    private readonly SeparatedValuesDialect _dialect;
    private readonly byte _separator;
    private readonly long _recordStartOffset;
    private int _nextOffset;
    private bool _finished;

    public SeparatedValuesUtf8FieldEnumerator(ReadOnlySpan<byte> record, SeparatedValuesDialect dialect)
        : this(record, dialect, 0)
    {
    }

    public SeparatedValuesUtf8FieldEnumerator(
        ReadOnlySpan<byte> record,
        SeparatedValuesDialect dialect,
        long recordStartOffset)
    {
        _record = record;
        _dialect = dialect;
        _separator = dialect.Separator;
        _recordStartOffset = recordStartOffset;
        _nextOffset = 0;
        _finished = false;
        Current = default;
    }

    public SeparatedValuesUtf8FieldEnumerator(ReadOnlySpan<byte> record, byte separator)
        : this(record, SeparatedValuesDialect.Strict(separator))
    {
    }

    public SeparatedValuesUtf8Field Current { get; private set; }

    public bool MoveNext()
    {
        if (_finished)
            return false;

        var start = _nextOffset;
        var trimmedStart = _dialect.WhitespaceMode == SeparatedValuesWhitespaceMode.Trim
            ? TrimStart(_record, start)
            : start;
        if (_dialect.Quote.HasValue && trimmedStart < _record.Length && _record[trimmedStart] == _dialect.Quote.Value)
        {
            var valueStart = trimmedStart + 1;
            var offset = valueStart;
            var needsUnescaping = false;

            while (offset < _record.Length)
            {
                var special = _dialect.IndexOfQuotedSpecial(_record[offset..]);
                if (special < 0)
                    break;
                offset += special;
                if (_record[offset] != _dialect.Quote.Value)
                {
                    if (_dialect.EscapeMode == SeparatedValuesEscapeMode.Backslash &&
                        _record[offset] == (byte)'\\' &&
                        offset + 1 < _record.Length)
                    {
                        needsUnescaping = true;
                        offset += 2;
                        continue;
                    }
                    offset++;
                    continue;
                }

                if (_dialect.EscapeMode == SeparatedValuesEscapeMode.Double &&
                    offset + 1 < _record.Length &&
                    _record[offset + 1] == _dialect.Quote.Value)
                {
                    needsUnescaping = true;
                    offset += 2;
                    continue;
                }

                Current = new SeparatedValuesUtf8Field(
                    _record[valueStart..offset],
                    valueStart,
                    true,
                    needsUnescaping,
                    _dialect.EscapeMode,
                    false,
                    _dialect.Quote);
                SetNextOffset(offset + 1);
                return true;
            }

            throw new DataSourceInputException(
                DataSourceInputFailureReason.UnterminatedQuotedField,
                new DataSourceInputLocation(byteOffset: _recordStartOffset + _record.Length));
        }

        var end = trimmedStart;
        while (end < _record.Length && _record[end] != _separator)
        {
            if (end - trimmedStart == 16)
            {
                var boundary = _record[end..].IndexOfAny(_separator, (byte)'\r', (byte)'\n');
                var limit = boundary < 0 ? _record.Length : end + boundary;
                if (_dialect.Quote is byte quote && _record[end..limit].Contains(quote))
                    throw new InvalidDataException("A quote may only appear at the beginning of a field.");
                end = limit;
                if (end == _record.Length || _record[end] == _separator) break;
            }
            if (_dialect.Quote.HasValue && _record[end] == _dialect.Quote.Value)
                throw new InvalidDataException("A quote may only appear at the beginning of a field.");
            if (_record[end] is (byte)'\r' or (byte)'\n')
                throw new InvalidDataException("An unquoted field cannot contain a carriage return or line feed.");
            end++;
        }

        var unquotedStart = trimmedStart;
        var valueEnd = _dialect.WhitespaceMode == SeparatedValuesWhitespaceMode.Trim
            ? TrimEnd(_record, unquotedStart, end)
            : end;
        Current = new SeparatedValuesUtf8Field(
            _record[unquotedStart..valueEnd],
            unquotedStart,
            false,
            false,
            _dialect.EscapeMode,
            _dialect.IsNullToken(_record[unquotedStart..valueEnd], false),
            _dialect.Quote);
        SetNextOffset(end);
        return true;
    }

    public void ValidateAllFields()
    {
        while (MoveNext())
        {
        }
    }

    private void SetNextOffset(int endOffset)
    {
        if (_dialect.WhitespaceMode == SeparatedValuesWhitespaceMode.Trim)
        {
            while (endOffset < _record.Length && IsWhitespace(_record[endOffset]))
                endOffset++;
        }

        if (endOffset == _record.Length)
        {
            _finished = true;
            return;
        }

        if (_record[endOffset] != _separator)
            throw new InvalidDataException("A field was not followed by the configured separator.");

        _nextOffset = endOffset + 1;
    }

    private static int TrimStart(ReadOnlySpan<byte> record, int start)
    {
        while (start < record.Length && IsWhitespace(record[start]))
            start++;
        return start;
    }

    private static int TrimEnd(ReadOnlySpan<byte> record, int start, int end)
    {
        while (end > start && IsWhitespace(record[end - 1]))
            end--;
        return end;
    }

    private static bool IsWhitespace(byte value)
    {
        return value is (byte)' ' or (byte)'\t';
    }
}

internal readonly ref struct SeparatedValuesUtf8Field
{
    public SeparatedValuesUtf8Field(
        ReadOnlySpan<byte> encodedValue,
        int encodedOffset,
        bool wasQuoted,
        bool needsUnescaping,
        SeparatedValuesEscapeMode escapeMode = SeparatedValuesEscapeMode.Double,
        bool isNullToken = false,
        byte? quote = (byte)'"')
    {
        EncodedValue = encodedValue;
        EncodedOffset = encodedOffset;
        WasQuoted = wasQuoted;
        NeedsUnescaping = needsUnescaping;
        EscapeMode = escapeMode;
        IsNullToken = isNullToken;
        Quote = quote;
    }

    public ReadOnlySpan<byte> EncodedValue { get; }

    public int EncodedOffset { get; }

    public bool WasQuoted { get; }

    public bool NeedsUnescaping { get; }

    public SeparatedValuesEscapeMode EscapeMode { get; }

    public bool IsNullToken { get; }

    public byte? Quote { get; }

    public string Decode() => Decode(null, -1, out _);

    internal string Decode(StructuredStringPool? pool, int ordinal, out int hint)
    {
        hint = -1;
        if (!NeedsUnescaping || EscapeMode == SeparatedValuesEscapeMode.None)
            return Encoding.UTF8.GetString(EncodedValue);

        byte[]? rented = null;
        Span<byte> destination = EncodedValue.Length <= 512
            ? stackalloc byte[EncodedValue.Length]
            : (rented = ArrayPool<byte>.Shared.Rent(EncodedValue.Length));
        try
        {
            var bytes = destination[..Unescape(destination)];
            return pool is null
                ? Encoding.UTF8.GetString(bytes)
                : pool.GetOrAddUtf8(ordinal, bytes, null, out hint);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    internal int Unescape(scoped Span<byte> destination)
    {
        var remaining = EncodedValue;
        var written = 0;
        var doubled = EscapeMode == SeparatedValuesEscapeMode.Double;
        var escape = doubled ? Quote : (byte)'\\';
        while (escape.HasValue)
        {
            var index = remaining.IndexOf(escape.Value);
            if (index < 0 || index + 1 == remaining.Length) break;
            remaining[..index].CopyTo(destination[written..]);
            written += index;
            if (!doubled || remaining[index + 1] == escape.Value) index++;
            destination[written++] = remaining[index];
            remaining = remaining[(index + 1)..];
        }

        remaining.CopyTo(destination[written..]);
        return written + remaining.Length;
    }

    public bool ValueEquals(ReadOnlySpan<byte> expected)
    {
        if (!NeedsUnescaping)
            return EncodedValue.SequenceEqual(expected);

        var expectedOffset = 0;
        for (var offset = 0; offset < EncodedValue.Length; offset++)
        {
            if (expectedOffset == expected.Length)
                return false;
            var value = EncodedValue[offset];
            if (EscapeMode == SeparatedValuesEscapeMode.Double &&
                Quote.HasValue &&
                value == Quote.Value &&
                offset + 1 < EncodedValue.Length &&
                EncodedValue[offset + 1] == Quote.Value)
                offset++;
            else if (EscapeMode == SeparatedValuesEscapeMode.Backslash &&
                     value == (byte)'\\' &&
                     offset + 1 < EncodedValue.Length)
                value = EncodedValue[++offset];
            if (value != expected[expectedOffset])
                return false;
            expectedOffset++;
        }

        return expectedOffset == expected.Length;
    }
}
