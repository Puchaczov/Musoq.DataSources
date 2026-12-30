using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Musoq.Converter;
using Musoq.Evaluator;
using Musoq.Runtime;
using Musoq.Schema;

namespace Musoq.DataSources.Os.Benchmarks;

internal sealed class Queries(string path, Reduction reduction, int workers, byte[][]? frames)
{
    private readonly CompilationOptions _options = new(maxDegreeOfParallelismOverride: workers);
    private readonly Provider _provider = new(frames);
    private readonly Logger _logger = new();

    private string Sql(bool full)
    {
        var flags = reduction == Reduction.Bits ? "ModeCode: bits[3], Quality: bits[5]" : "Flags: byte";
        var nested = reduction == Reduction.Nested;
        var reading = nested ? "binary Reading { Delta: int le }; " : "";
        var value = nested ? "substream[4] as Reading exact" : "int le";
        var term = reduction switch
        {
            Reduction.Bits => "x.ModeCode",
            Reduction.Variable => "Length(x.Info)",
            Reduction.Conditional => "case when x.Flags = 35 then x.Magnitude else 0 end",
            Reduction.Nested => "x.Magnitude.Delta",
            Reduction.Selective => "x.Channel",
            _ => "x.Magnitude"
        };
        var function = reduction == Reduction.Malformed ? "TryInterpret" : "Interpret";
        var input = frames == null ? "r.GetFileBytes()" : "r.Payload";
        var directory = path.Replace('\\', '/').Replace("'", "''");
        var source = frames == null ? $"os.files('{directory}', false)" : "resident.frames()";
        var projection = full
            ? "x.Flags, x.Channel, x.Magnitude, x.Info"
            : $"Count(*) as SamplesRead, Sum(ToInt64({term})) as Total";
        return reading + $"binary Sensor {{ {flags}, Channel: byte, Magnitude: {value}, Size: byte, Info: byte[Size] }}; "
            + "binary Frame { Samples: Sensor repeat until eof }; "
            + $"select {projection} from {source} r cross apply {function}<Frame>({input}) f cross apply f.Samples x";
    }

    internal void Inspect(string output)
    {
        var sql = Sql(false);
        var name = $"Files{reduction}";
        var view = InstanceCreator.CompileForInspection(sql, name, _provider, _logger, _options);
        var built = InstanceCreator.CompileArtifactWithDiagnostics(sql, name, _provider, _logger, _options);
        var artifact = built.Artifact ?? throw new InvalidDataException(string.Join(", ", built.Diagnostics));
        Directory.CreateDirectory(output);
        var prefix = Path.Combine(output, name);
        File.WriteAllLines(prefix + ".txt",
            [sql, view.LogicalPlanText, view.PhysicalPlanText, view.PlanningText, view.ExecutionPlanText]);
        File.WriteAllText(prefix + ".cs", view.GeneratedCSharpCode);
        File.WriteAllBytes(prefix + ".dll", artifact.AssemblyBytes);
    }

    internal CompiledQuery Compile(bool full) =>
        InstanceCreator.CompileForExecution(Sql(full), $"Files{reduction}", _provider, _logger,
            full ? new CompilationOptions(usePrimitiveTypeValidation: false, maxDegreeOfParallelismOverride: workers)
                : _options);

    private sealed class Provider(byte[][]? data) : ISchemaProvider
    {
        public ISchema GetSchema(string name) => data == null ? new OsSchema() : new ResidentSchema(data);
    }

    private sealed class Logger : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;
        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }
}
