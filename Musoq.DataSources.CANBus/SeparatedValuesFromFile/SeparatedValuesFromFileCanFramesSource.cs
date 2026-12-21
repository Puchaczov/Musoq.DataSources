using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CsvHelper;
using CsvHelper.Configuration;
using DbcParserLib.Model;
using Musoq.DataSources.CANBus.Components;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.CANBus.SeparatedValuesFromFile;

internal class SeparatedValuesFromFileCanFramesSource : MessageFrameSourceBase
{
    private readonly string _bigOrLittle;
    private readonly ICANBusApi _canBusApi;
    private readonly FileInfo _file;
    private readonly string _idOfType;
    private readonly MessagesLookup _messages;
    private readonly Dictionary<uint, Message> _byId = new();
    private bool _duplicateIds;

    public SeparatedValuesFromFileCanFramesSource(string framesCsvPath, ICANBusApi canBusApi,
        SourceExecutionContext executionContext, string idOfType, string bigOrLittle)
        : base(executionContext)
    {
        _messages = new MessagesLookup();
        _file = new FileInfo(framesCsvPath);
        _canBusApi = canBusApi;
        _idOfType = idOfType;
        _bigOrLittle = bigOrLittle;
    }

    protected override HashSet<string> AllMessagesSet => _messages.Select(f => f.Key).ToHashSet();

    protected override async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var messages = await _canBusApi.GetMessagesAsync(cancellationToken);

        foreach (var message in messages)
        {
            _messages.Add(message.Name, message);
            if (!_byId.TryAdd(message.ID, message)) _duplicateIds = true;
        }
    }

    protected override async IAsyncEnumerable<SourceCanFrame> GetFramesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(_file.FullName, Encoding.UTF8);
        var configuration = new CsvConfiguration(CultureInfo.CurrentCulture)
        {
            DetectDelimiter = true,
            HeaderValidated = null,
            MissingFieldFound = null
        };

        var convertFrom = _idOfType switch
        {
            "hex" => ConvertFrom.Hex,
            "dec" => ConvertFrom.Decimal,
            "bin" => ConvertFrom.Binary,
            _ => throw new ArgumentOutOfRangeException(nameof(_idOfType), _idOfType, null)
        };

        var keepId = _duplicateIds ? null : TakeIdFilter();
        using var csvReader = new CsvReader(reader, configuration);
        while (await csvReader.ReadAsync())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = csvReader.GetRecord<SeparatedValuesFromFileCanFrameEntity>();

            if (record is null)
                throw new InvalidOperationException("Record cannot be null.");

            // Payload validation precedes ID conversion even when the frame will be rejected.
            var payload = ParsePayload(record.Data);
            var id = ConvertStringToUInt32(record.ID, convertFrom);
            if (keepId != null && !keepId(id)) continue;
            var canFrame = new CANFrame(id, payload.GetBytes(_bigOrLittle == "little"));

            // Duplicate IDs must still fail only when the corresponding frame is encountered.
            var message = _duplicateIds
                ? _messages.SingleOrDefault(f => f.Value.ID == canFrame.Id).Value
                : _byId.GetValueOrDefault(canFrame.Id);
            yield return new SourceCanFrame(record.Timestamp, canFrame, record.DLC, message);
        }
    }

    private static Payload ParsePayload(string? text)
    {
        if (text is null) return new Payload(0, []);
        if (text.StartsWith("0x")) return new Payload(Convert.ToUInt64(text[2..], 16));
        if (text.All(char.IsDigit)) return new Payload(ulong.Parse(text));
        if (text.StartsWith("0b")) return new Payload(Convert.ToUInt32(text[2..], 2), Binary: true);
        return new Payload(0, Convert.FromHexString(text.PadLeft(16, '0')));
    }

    private readonly record struct Payload(ulong Value, byte[]? Raw = null, bool Binary = false)
    {
        public byte[] GetBytes(bool littleEndian)
        {
            if (Raw != null) return Raw;
            var bytes = Binary ? BitConverter.GetBytes((uint)Value) : BitConverter.GetBytes(Value);
            if (BitConverter.IsLittleEndian != littleEndian) Array.Reverse(bytes);
            return bytes;
        }
    }

    private static uint ConvertStringToUInt32(string? recordData, ConvertFrom convertFrom)
    {
        if (recordData is null)
            return 0;

        switch (convertFrom)
        {
            case ConvertFrom.Hex:
                return uint.Parse(recordData.StartsWith("0x") ? recordData[2..] : recordData, NumberStyles.HexNumber);
            case ConvertFrom.Decimal:
                return uint.Parse(recordData);
            case ConvertFrom.Binary:
                var binaryString = recordData.StartsWith("0b") ? recordData[2..] : recordData;
                return Convert.ToUInt32(binaryString, 2);
            default:
                return uint.Parse(recordData, NumberStyles.HexNumber);
        }
    }

    private enum ConvertFrom
    {
        Hex,
        Decimal,
        Binary
    }

    // ReSharper disable once ClassNeverInstantiated.Local
    [SuppressMessage("ReSharper", "InconsistentNaming")]
    private class SeparatedValuesFromFileCanFrameEntity
    {
        public ulong Timestamp { get; set; }

        public string? ID { get; set; }

        public byte? DLC { get; set; }

        public string? Data { get; set; }
    }
}
