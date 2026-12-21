using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Musoq.DataSources.Git;
using Musoq.DataSources.Json;
using Musoq.DataSources.Search;
using Musoq.DataSources.SeparatedValues;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using Microsoft.Extensions.Logging.Abstractions;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
var size = int.Parse(args[0]);
var original = bool.Parse(args[1]);
if (args[2] == "generate")
{
    Fixture.Generate(size, original);
    return;
}

var passes = int.Parse(args[2]);
using var output = new StreamWriter(args[3]) { AutoFlush = true };
Console.WriteLine($"GC server={System.Runtime.GCSettings.IsServerGC}, processors={Environment.ProcessorCount}");
var selected = 0;
foreach (var test in Fixture.Cases(size, original))
{
    if (args.Length > 4 && !test.Name.StartsWith(args[4], StringComparison.Ordinal)) continue;
    selected++;
    Console.WriteLine(test.Name);
    var settings = EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables();
    var start = Stopwatch.GetTimestamp();
    using var query = InstanceCreatorHelpers.CompileForExecution(test.Sql, Guid.NewGuid().ToString(),
        new Provider(), settings);
    Write("initial-prepare", 0, Stopwatch.GetElapsedTime(start).Ticks, null, null, 0);
    var actual = new List<string>();
    var check = Consume(int.MaxValue, actual);
    if (!actual.Order(StringComparer.Ordinal).SequenceEqual(test.Expected.Order(StringComparer.Ordinal)))
        throw new InvalidDataException($"{test.Name} expected {test.Expected.Length} ({test.Expected.FirstOrDefault()}), got {actual.Count} ({actual.FirstOrDefault()})");
    Write("verified", 0, null, null, check.Rows, check.Hash);
    if (passes == 0) continue;
    foreach (var (phase, limit) in new[] { ("first", 1), ("preview", 10), ("full", int.MaxValue) })
    {
        for (var pass = -2; pass < passes; pass++)
        {
            var bytes = GC.GetTotalAllocatedBytes(true);
            start = Stopwatch.GetTimestamp();
            var value = Consume(limit, null);
            var ticks = Stopwatch.GetElapsedTime(start).Ticks;
            bytes = GC.GetTotalAllocatedBytes(true) - bytes;
            if (value.Rows != Math.Min(check.Rows, limit) || limit == int.MaxValue && value != check)
                throw new InvalidDataException(test.Name);
            Write(phase, pass, phase == "first" && value.Rows == 0 ? null : ticks, bytes, value.Rows, value.Hash);
        }
    }

    for (var pass = -1; pass < passes; pass++)
    {
        var bytes = GC.GetTotalAllocatedBytes(true);
        start = Stopwatch.GetTimestamp();
        using var prepared = InstanceCreatorHelpers.CompileForExecution(test.Sql, Guid.NewGuid().ToString(),
            new Provider(), settings);
        var ticks = Stopwatch.GetElapsedTime(start).Ticks;
        Write("prepare", pass, ticks, GC.GetTotalAllocatedBytes(true) - bytes, null, 0);
    }

    (int Rows, long Hash) Consume(int limit, List<string>? values)
    {
        var rows = 0;
        long hash = 0;
        // Run belongs inside the measurement. Core 17 can have finished the entire query here.
        foreach (var row in query.Run())
        {
            switch (test.Shape)
            {
                case "count":
                    var n = row.GetValue<long>(0);
                    hash += n;
                    values?.Add(n.ToString());
                    break;
                case "narrow":
                case "wide":
                    var id = row.GetValue<long>(0);
                    hash += id;
                    if (test.Shape == "narrow") values?.Add(id.ToString());
                    else
                    {
                        var name = row.GetValue<string>(1);
                        var body = row.GetValue<string>(2);
                        var number = row.GetValue<long>(3);
                        hash += (name?.Length ?? -1) + body.Length + number;
                        values?.Add($"{id}|{name ?? "<null>"}|{body}|{number}");
                    }
                    break;
                case "search":
                    var path = row.GetValue<string>(0);
                    var line = row.GetValue<long>(1);
                    var matches = row.GetValue<long>(2);
                    hash += path.Length + line + matches;
                    values?.Add($"{path.Replace('\\','/')}|{line}|{matches}");
                    break;
                default:
                    var text = row.GetValue<string>(0);
                    hash += text.Length;
                    values?.Add(test.Shape == "patch" ? text.ReplaceLineEndings("\n").TrimEnd() : text);
                    break;
            }
            if (++rows == limit) break;
        }
        return (rows, hash);
    }

    void Write(string phase, int pass, long? ticks, long? bytes, int? rows, long hash) =>
        output.WriteLine(JsonSerializer.Serialize(new { test.Name, test.Sql, phase, pass, ticks, bytes, rows, hash }));
}
if (selected == 0) throw new ArgumentException("No matching workloads.");

// Use a fresh path for each discovery, with the copy outside the timed section.
foreach (var input in new[] { "otel100k.csv", "early.json", "late.json" })
{
    var csv = input.EndsWith(".csv", StringComparison.Ordinal);
    for (var pass = -1; pass < passes; pass++)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.Copy(input, path, true);
            var context = new SourceMetadataContext("probe", CancellationToken.None, [],
                new Dictionary<string, string>(), NullLogger.Instance);
            ISchema schema = csv ? new SeparatedValuesSchema() : new JsonSchema();
            var before = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            var table = csv ? schema.GetTableByName("comma", context, path, true, 0)
                : schema.GetTableByName("file", context, path);
            var ticks = Stopwatch.GetElapsedTime(start).Ticks;
            var bytes = GC.GetTotalAllocatedBytes(true) - before;
            if (table.Columns.Length != (csv ? 7 : 6)) throw new InvalidDataException(input);
            output.WriteLine(JsonSerializer.Serialize(new { Name = input, phase = "discovery", pass, ticks, bytes }));
        }
        finally { File.Delete(path); }
    }
}

internal sealed class Provider : ISchemaProvider
{
    public ISchema GetSchema(string name) => name.TrimStart('#').ToLowerInvariant() switch
    {
        "json" => new JsonSchema(),
        "separatedvalues" => new SeparatedValuesSchema(),
        "search" => new SearchSchema(),
        "git" => new GitSchema(),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
}
