using System.Linq;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.CompilerServices;
using Musoq.DataSources.DotNetDiagnostics.Reader;

if (args is ["matrix"] or ["matrix", _])
{
    Matrix.Run(args.Length == 2 ? args[1] : null);
    return;
}
if (args is ["hold", var graph, var variant])
{
    HeapLab.Hold(graph, variant == "candidate");
    return;
}
if (args is ["workload", var workload, var mode, var rounds])
{
    await Lab.Run(workload, mode == "candidate", int.Parse(rounds));
    return;
}
if (args is ["verify", var id, var iterations, var delta])
{
    Lab.Verify(
        id,
        int.Parse(iterations),
        double.Parse(delta, System.Globalization.CultureInfo.InvariantCulture)
    );
    return;
}

if (args is ["b33"] or ["musoq"])
{
    RunQuery("B33_OverlapsJoin", 8191);
    if (args[0] == "musoq")
    {
        RunQuery("B05_Membership", 2048);
        RunQuery("B14_Group", 4);
        RunQuery("B07_EqualityJoin", 4096);
        RunQuery("B01_Wide", 4096);
    }
    return;
}

static void RunQuery(string name, int expected)
{
    var scenario = Musoq.Benchmarks.Scenarios.ScenarioCatalog.Get(name);
    var fixture = Musoq.Benchmarks.Scenarios.FixtureCatalog.Prepare(scenario, 4096);
    Workload.Log.CompileStart(name);
    using var query = Musoq.Converter.InstanceCreator.CompileForExecution(
        scenario.Sql,
        name,
        fixture.CreateSchemaProvider(),
        new SilentLogger(),
        new Musoq.Evaluator.CompilationOptions(
            Musoq.Evaluator.ParallelizationMode.Full,
            usePrimitiveTypeValidation: true
        )
    );
    Workload.Log.CompileStop(name);
    Workload.Log.ExecuteStart(name);
    for (int i = 0; i < 20; i++)
    {
        var count = query.Run().Count();
        if (count != expected)
            throw new InvalidOperationException($"Unexpected {name} result {count}");
    }
    Workload.Log.ExecuteStop(name);
    Console.WriteLine($"{name}: 20 runs of {expected} rows.");
}

if (args is ["report", var suite])
{
    Lab.Report(suite == "Full");
    return;
}

if (args is ["compare-profile", var capture])
{
    foreach (var profile in new[] { false, true })
    {
        var target = profile ? "compact.midx" : "full.midx";
        long peak = 0, etlx = 0;
        using var cancel = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    long temp = Directory.EnumerateDirectories(Path.GetTempPath(), "musoq-events-*")
                        .SelectMany(dir => Directory.EnumerateFiles(dir)).Sum(f => new FileInfo(f).Length);
                    etlx = Math.Max(etlx, temp);
                    peak = Math.Max(peak, temp + Directory.EnumerateFiles(".", target + "-*")
                        .Sum(f => new FileInfo(f).Length));
                }
                catch (IOException) { /* Staging and conversion files can disappear between samples. */ }
                await Task.Delay(10);
            }
        });
        var timer = Stopwatch.StartNew();
        Store.IndexSelected(capture, target, false, [], default, profile);
        timer.Stop();
        cancel.Cancel();
        await sampler;
        using var db = Store.Read(target, default);
        var samples = Relation.Find("threadSamples");
        var n = db.Rows<SampleRow>(samples).Count();
        var warm = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
            if (db.Rows<SampleRow>(samples).Count() != n)
                throw new InvalidDataException();
        warm.Stop();
        Console.WriteLine($"PROFILE {target} {db.Bytes} {timer.ElapsedMilliseconds} {peak} {etlx} {warm.Elapsed.Ticks / 50} {n}");
        db.Dispose();
        File.Delete(target);
    }
    return;
}

if (args is ["index", var original, var destination])
{
    Store.Index(original, destination, false, null, default);
    return;
}

if (args is ["measure", var path, var relation])
{
    var clock = Stopwatch.StartNew();
    using var process = Process.GetCurrentProcess();
    var cpu = process.TotalProcessorTime;
    var before = GC.GetTotalAllocatedBytes(true);
    using var store = Store.Read(path, default, target: Relation.Find(relation));
    var open = clock.Elapsed;
    var table = Relation.Find(relation);
    var count = store.Rows<object>(table).LongCount();
    if (Environment.GetEnvironmentVariable("MUSOQ_LAB_SUITE") != null)
    {
        var scanMode = path.EndsWith(".midx") ? "index" : "raw";
        Console.WriteLine(
            $"SCAN {scanMode} {count} {open.Ticks / 10} {clock.Elapsed.Ticks / 10} {(process.TotalProcessorTime - cpu).Ticks / 10} {GC.GetTotalAllocatedBytes(true) - before} {store.Bytes}"
        );
        return;
    }
    Console.WriteLine(
        System.Text.Json.JsonSerializer.Serialize(
            new
            {
                relation,
                count,
                inputBytes = new FileInfo(path).Length,
                openMs = open.TotalMilliseconds,
                totalMs = clock.Elapsed.TotalMilliseconds,
                allocated = GC.GetTotalAllocatedBytes(true) - before,
                peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64,
                databaseBytes = store.Bytes,
                cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
            }
        )
    );
    return;
}

var retained = new List<Sample>();
var events = Workload.Log;
Console.WriteLine(Environment.ProcessId);
var watch = Stopwatch.StartNew();
int round = 0;
while (watch.Elapsed < TimeSpan.FromSeconds(args.Length == 0 ? 5 : int.Parse(args[0])))
{
    events.OperationStart(round);
    if (args.Contains("--async"))
        await Task.Delay(1);
    var batch = args.Contains("--gc-heavy") ? [] : Allocate();
    if (args.Contains("--retain"))
        retained.AddRange(batch);
    if (args.Contains("--gc-heavy") || round % 5 == 0)
    {
        if (!args.Contains("--allocation-heavy"))
            GC.Collect();
        try
        {
            throw new InvalidOperationException("controlled");
        }
        catch (InvalidOperationException) { }
        using var ready = new ManualResetEventSlim();
        var gate = new object();
        var worker = Task.Run(() =>
        {
            lock (gate)
            {
                ready.Set();
                Thread.Sleep(20);
            }
        });
        ready.Wait();
        lock (gate)
        {
            HotLoop();
        }
        worker.Wait();
    }
    if (args.Contains("--slow"))
        Thread.Sleep(100);
    HotLoop();
    events.OperationStop(round++);
    Thread.Sleep(25);
}
if (args.Contains("--async"))
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Request(string id, string outcome)
    {
        events.RequestStart(id);
        await gate.Task;
        HotLoop();
        events.RequestStop(id, outcome);
    }

    var first = Request("one", "ok");
    var second = Request("two", "canceled");
    gate.SetResult();
    await Task.WhenAll(first, second);
}
GC.KeepAlive(retained);
GC.KeepAlive(events);

[MethodImpl(MethodImplOptions.NoInlining)]
static Sample[] Allocate() =>
    Enumerable.Range(0, 256).Select(i => new Sample(i, new byte[1024])).ToArray();

[MethodImpl(MethodImplOptions.NoInlining)]
static void HotLoop()
{
    double value = 0;
    for (var i = 0; i < 1_000_000; i++)
        value += Math.Sqrt(i);
    GC.KeepAlive(value);
}

sealed class SilentLogger : Musoq.Converter.ILoggerResolver
{
    public Microsoft.Extensions.Logging.ILogger ResolveLogger() =>
        Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public Microsoft.Extensions.Logging.ILogger<T> ResolveLogger<T>() =>
        Microsoft.Extensions.Logging.Abstractions.NullLogger<T>.Instance;
}

sealed record Sample(int Id, byte[] Payload);

[EventSource(Name = "Diagnostics-Workload")]
sealed class Workload : EventSource
{
    internal static readonly Workload Log = new();

    [Event(7, Opcode = EventOpcode.Start)]
    public void RequestStart(string executionId) => WriteEvent(7, executionId);

    [Event(8, Opcode = EventOpcode.Stop)]
    public void RequestStop(string executionId, string status) => WriteEvent(8, executionId, status);

    [Event(3, Opcode = EventOpcode.Start)]
    public void CompileStart(string scenario) => WriteEvent(3, scenario);

    [Event(4, Opcode = EventOpcode.Stop)]
    public void CompileStop(string scenario) => WriteEvent(4, scenario);

    [Event(5, Opcode = EventOpcode.Start)]
    public void ExecuteStart(string scenario) => WriteEvent(5, scenario);

    [Event(6, Opcode = EventOpcode.Stop)]
    public void ExecuteStop(string scenario) => WriteEvent(6, scenario);

    [Event(1, Opcode = EventOpcode.Start)]
    public void OperationStart(int iteration) => WriteEvent(1, iteration);

    [Event(2, Opcode = EventOpcode.Stop)]
    public void OperationStop(int iteration) => WriteEvent(2, iteration);
}
