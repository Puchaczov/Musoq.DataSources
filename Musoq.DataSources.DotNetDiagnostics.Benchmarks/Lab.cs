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
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Store.Index(
            "b33.nettrace",
            "b33.midx",
            false,
            new Selection("Diagnostics-Workload", "Execute/Start", "scenario"),
            default
        );
        Triage("b33.midx", clock);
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
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Store.Index(trace, index, false, null, default);
            if (scenario == "CpuHotspot" && name == "candidate")
                Triage(index, clock);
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
            if (scenario == "JitPressure")
            {
                var compiled = db.Compilations(default, false).Cast<Compilation>().ToArray();
                if (compiled.Length != db.Counts()["jit"] || !compiled.Any(c => c.NativeCodeBytes > 0)
                    || !db.Optimization<MethodVersion>(default, "versionsV1").Any())
                    throw new InvalidDataException("Missing observation for compiled method versions");
            }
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

    // Exercise the same SQL path as an investigator. Only aggregate verification metrics leave the lab.
    private static void Triage(string index, System.Diagnostics.Stopwatch clock)
    {
        object?[][] Run(string sql)
        {
            using var query = Musoq.Converter.InstanceCreator.CompileForExecution(
                sql, Guid.NewGuid().ToString(), new DotNetSchemaProvider(), new SilentLogger(),
                new Musoq.Evaluator.CompilationOptions(Musoq.Evaluator.ParallelizationMode.Full,
                    usePrimitiveTypeValidation: true));
            return query.Run().Select(r => r.ReadValues()).ToArray();
        }

        var capture = $"'{index}'";
        var quality = Run($"select Observations, EventsLost from dotnet.captureQuality({capture}) "
            + "where Measurement='threadSamples'").Single();
        var ranked = Run($"select MethodName, ExclusiveSamples from dotnet.hotspots({capture}) "
            + "where Measurement='threadSamples' and MethodName is not null and ExclusiveSamples>0 "
            + "order by ExclusiveSamples desc take 10");
        if (Convert.ToInt64(quality[0]) <= 0 || Convert.ToInt32(quality[1]) != 0 || ranked.Length == 0)
            throw new InvalidDataException("Missing observation for triage");
        int edges = 0;
        foreach (var row in ranked)
        {
            var method = ((string)row[0]!).Replace("'", "''");
            edges = Run($"select Samples from dotnet.callers({capture}, r'{method}') "
                + "where Measurement='threadSamples' order by Samples desc take 5").Length;
            if (edges > 0)
                break;
        }
        var phases = Run($"select DurationUs from dotnet.executionWindows({capture}) "
            + "where ProviderName='Diagnostics-Workload'");
        if (edges == 0 || phases.Length == 0)
            throw new InvalidDataException("Missing observation for call path or phases");
        Console.WriteLine($"TRIAGE {clock.ElapsedMilliseconds} {quality[0]} {ranked.Length} {edges} {phases.Length}");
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
        // Lab recipes return one numeric observation per row. Keep multiplicity
        // and compare the entire sorted result before aggregating regression scores.
        return query.Run()
            .Select(row =>
                Convert.ToDouble(
                    row.ReadValue(0) ?? throw new InvalidDataException("Missing observation")
                )
            )
            .Order()
            .ToArray();
    }
}
