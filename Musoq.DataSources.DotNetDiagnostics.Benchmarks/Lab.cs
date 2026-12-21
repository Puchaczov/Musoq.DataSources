using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Musoq.DataSources.DotNetDiagnostics;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

internal static class Lab
{
    internal static async Task Run(string scenario, bool problem, int iterations)
    {
        var events = Workload.Log;
        // Initialize the provider and timer before opening the first measured interval.
        var methods = scenario == "JitPressure" ? GenerateMethods() : [];
        if (!problem)
            foreach (var method in methods)
                method();
        Thread.Sleep(100);
        for (var i = 0; i < iterations; i++)
        {
            events.OperationStart(i);
            switch (scenario)
            {
                case "Calibration":
                    Thread.Sleep(problem ? 20 : 1);
                    break;
                case "CpuHotspot":
                    HotKernel(problem ? 30_000_000 : 100);
                    break;
                case "AllocationStorm":
                    AllocateBatch(problem ? 8192 : 8, 1024);
                    break;
                case "LargeObjects":
                    AllocateBatch(16, problem ? 262144 : 1024);
                    break;
                case "GcPressure":
                    AllocateBatch(problem ? 128 : 2, 1024);
                    if (problem)
                        GC.Collect();
                    break;
                case "LockContention":
                    Contend(problem);
                    break;
                case "ThreadPoolStarvation":
                    QueueWork(problem);
                    break;
                case "ExceptionStorm":
                    ThrowBatch(problem);
                    break;
                case "AsyncBottleneck":
                    var requests = Enumerable.Range(0, 6).Select(_ => Task.Delay(30));
                    if (problem)
                    {
                        foreach (var request in requests)
                            await request;
                    }
                    else
                        await Task.WhenAll(requests);
                    break;
                case "JitPressure":
                    foreach (var method in methods)
                        method();
                    break;
                default:
                    throw new ArgumentException(nameof(scenario));
            }
            events.OperationStop(i);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    private static void HotKernel(int size)
    {
        double sum = 0;
        for (var i = 0; i < size; i++)
            sum += Math.Sqrt(i);
        GC.KeepAlive(sum);
    }

    private static void AllocateBatch(int count, int size)
    {
        var buffers = new byte[count][];
        for (var i = 0; i < count; i++)
            buffers[i] = new byte[size];
        GC.KeepAlive(buffers);
    }

    private static void Contend(bool problem)
    {
        using var held = new ManualResetEventSlim();
        var gate = new object();
        var worker = new Thread(() =>
        {
            lock (gate)
            {
                held.Set();
                if (problem)
                    Thread.Sleep(60);
            }
            if (!problem)
                Thread.Sleep(60);
        });
        worker.Start();
        held.Wait();
        lock (gate)
            Thread.SpinWait(100);
        worker.Join();
    }

    private static void QueueWork(bool problem)
    {
        if (!ThreadPool.SetMinThreads(2, 2) || !ThreadPool.SetMaxThreads(2, 2))
            throw new InvalidOperationException();
        using var release = new ManualResetEventSlim(!problem);
        using var ready = new CountdownEvent(2);
        var blockers = Enumerable
            .Range(0, 2)
            .Select(_ =>
                Task.Run(() =>
                {
                    ready.Signal();
                    release.Wait();
                })
            )
            .ToArray();
        ready.Wait();
        var jobs = Enumerable
            .Range(0, 64)
            .Select(_ => Task.Run(() => Thread.SpinWait(100)))
            .ToArray();
        Thread.Sleep(2300);
        release.Set();
        Task.WaitAll(blockers);
        Task.WaitAll(jobs);
    }

    private static void ThrowBatch(bool problem)
    {
        for (var i = 0; i < 128; i++)
        {
            try
            {
                if (problem)
                    throw new InvalidOperationException("controlled");
            }
            catch (InvalidOperationException) { }
        }
    }

    private static Action[] GenerateMethods()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("SyntheticJit"),
            AssemblyBuilderAccess.Run
        );
        var type = assembly.DefineDynamicModule("SyntheticJit").DefineType("SyntheticMethods");
        for (int i = 0; i < 128; i++)
        {
            var method = type.DefineMethod(
                $"Run{i}",
                MethodAttributes.Public | MethodAttributes.Static,
                typeof(void),
                Type.EmptyTypes
            );
            method.GetILGenerator().Emit(OpCodes.Ret);
        }
        return type.CreateType()!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(m => m.CreateDelegate<Action>())
            .ToArray();
    }

    internal static void Report(bool full)
    {
        string[] names =
        [
            "B33_OverlapsJoin",
            "B05_Membership",
            "B14_Group",
            "B07_EqualityJoin",
            "B01_Wide",
        ];
        if (!full)
            names = names[..1];
        Store.Index(
            "b33.nettrace",
            "b33.midx",
            false,
            new Selection("Diagnostics-Workload", "Execute/Start", "scenario"),
            default
        );
        using var db = Store.Read("b33.midx", default);
        var labels = db.Rows<PayloadRow>(Relation.Find("eventPayloads")).OrderBy(p => p.EventIndex);
        var phases = db.Rows<SpanRow>(Relation.Find("activities"))
            .Where(s => s.ProviderName == "Diagnostics-Workload")
            .OrderBy(s => s.StartUs)
            .ToArray();
        if (
            !names.SequenceEqual(labels.Select(p => p.FieldValue))
            || phases.Length != names.Length * 2
        )
            throw new InvalidDataException("Incomplete benchmark markers");
        var pauses = db.Rows<PauseRow>(Relation.Find("gcPauses")).ToArray();
        var allocations = db.Rows<AllocationRow>(Relation.Find("allocations")).ToArray();
        for (int i = 0; i < names.Length; i++)
        {
            var compile = phases[2 * i];
            var execute = phases[2 * i + 1];
            var sampledBytes = allocations
                .Where(a =>
                    a.ProcessId == execute.ProcessId
                    && a.TimestampUs >= execute.StartUs
                    && a.TimestampUs < execute.EndUs
                )
                .Sum(a => a.AllocationAmountBytes ?? 0);
            var pauseUs = pauses
                .Where(p => p.ProcessId == execute.ProcessId)
                .Sum(p =>
                    Math.Max(
                        0,
                        Math.Min(execute.EndUs, p.EndUs) - Math.Max(execute.StartUs, p.StartUs)
                    )
                );
            Console.WriteLine(
                $"MUSOQ {names[i]} {compile.DurationUs} {execute.DurationUs} {sampledBytes} {pauseUs}"
            );
        }
    }

    internal static void Verify(string scenario, int iterations, double minimum)
    {
        var recipe = File.ReadAllText($"/recipes/{scenario}.sql");
        double Score(string name)
        {
            var trace = name + (iterations == 0 ? ".dmp" : ".nettrace");
            var index = name + ".midx";
            Store.Index(trace, index, false, null, default);
            using var db = Store.Read(index, default);
            var indexed = Measure(recipe, index);
            var direct = Measure(recipe, trace);
            if (!indexed.SequenceEqual(direct))
                throw new InvalidDataException("Raw and indexed query results differ");
            if (iterations == 0)
            {
                if (name == "candidate")
                    HeapLab.Validate(db, scenario);
                return indexed.Sum();
            }
            Measurement.RequireComplete(
                db.Rows<SpanRow>(Relation.Find("activities")),
                iterations,
                db.Rows<TraceRow>(Relation.Find("traces")).Single().EventsLost
            );
            if (
                scenario == "JitPressure"
                && !db.Rows<AssemblyRow>(Relation.Find("assemblies"))
                    .Any(a => a.AssemblyName.StartsWith("SyntheticJit"))
            )
                throw new InvalidDataException("Missing dynamic assembly");
            if (scenario == "ThreadPoolStarvation" && name == "candidate")
            {
                if (
                    !db.Rows<WorkerRow>(Relation.Find("threadPool")).Any()
                    || !db.Rows<TaskRow>(Relation.Find("tasks")).Any()
                    || !db.Rows<SpanRow>(Relation.Find("waits")).Any(w => w.DurationUs > 0)
                )
                    throw new InvalidDataException("Missing worker, task or wait events");
            }
            return indexed.Sum();
        }
        var control = Score("control");
        var candidate = Score("candidate");
        Console.WriteLine($"METRIC {control:F0} {candidate:F0}");
        if (!(candidate - control >= minimum))
            throw new InvalidDataException("Expected regression missing");
    }

    private static double[] Measure(string recipe, string path)
    {
        using var query = Musoq.Converter.InstanceCreator.CompileForExecution(
            recipe.Replace("capture.midx", path),
            Guid.NewGuid().ToString(),
            new DotNetSchemaProvider(),
            new SilentLogger(),
            new Musoq.Evaluator.CompilationOptions(
                Musoq.Evaluator.ParallelizationMode.Full,
                usePrimitiveTypeValidation: true
            )
        );
        var rows = query.Run().ToList();
        // Lab recipes return one numeric observation per row. Keep multiplicity
        // and compare the entire sorted result before aggregating regression scores.
        return Enumerable
            .Range(0, rows.Count)
            .Select(i =>
                Convert.ToDouble(
                    rows[i].ReadValue(0) ?? throw new InvalidDataException("Missing observation")
                )
            )
            .Order()
            .ToArray();
    }
}
