using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed record SourceEvidence(int StackId, int Depth, string Signature, int Age, int MethodToken, int IlOffset);

internal sealed partial class ExecutionReader(string id, Store db)
{
    private readonly HashSet<int> _stacks = [];
    private readonly HashSet<int> _methods = [];
    private readonly Dictionary<
        (int Pid, int Runtime, long Method),
        (long Start, string Name)
    > _compilations = [];
    private readonly Dictionary<(int, long), string> _modules = [];
    private bool _cpu;

    internal void Read(TraceEvent e, TraceCallStack? stack, long time, bool expand = true)
    {
        int pid = e.ProcessID,
            tid = e.ThreadID;
        if (expand)
            Expand(stack);
        if (db.Target == null)
            RecordOptimization(e, time);
        switch (e)
        {
            case Microsoft.Diagnostics.Tracing.Parsers.Kernel.SampledProfileTraceData:
                Sample(
                    true,
                    new SampleRow(
                        id,
                        pid,
                        tid,
                        time,
                        stack == null ? null : (int)stack.CallStackIndex,
                        stack?.CodeAddress.ModuleName,
                        stack?.CodeAddress.FullMethodName
                    )
                );
                break;
            case ModuleLoadUnloadTraceData module when e.EventName == "Loader/ModuleLoad":
                Module(pid, module.ModuleID, module.ModuleILFileName);
                break;
            case AssemblyLoadUnloadTraceData a
                when e.EventName is "Loader/AssemblyLoad" or "Loader/AssemblyUnload":
                db.Add(
                    "assemblies",
                    new AssemblyRow(
                        id,
                        pid,
                        time,
                        a.AssemblyID,
                        a.FullyQualifiedAssemblyName,
                        e.EventName
                    )
                );
                break;
            case MethodJittingStartedTraceData start:
                Start(
                    pid,
                    start.ClrInstanceID,
                    start.MethodID,
                    time,
                    start.MethodNamespace + "." + start.MethodName + start.MethodSignature
                );
                break;
            case MethodLoadUnloadVerboseTraceData end when e.EventName == "Method/LoadVerbose":
                Stop(pid, end.ClrInstanceID, end.MethodID, tid, end.ModuleID, time, end);
                break;
        }
    }

    internal void Expand(TraceCallStack? stack)
    {
        if (stack != null && BeginStack((int)stack.CallStackIndex))
        {
            var key = (int)stack.CallStackIndex;
            int depth = 0;
            for (var frame = stack; frame != null; frame = frame.Caller)
            {
                var code = frame.CodeAddress;
                int? methodId = code.Method == null ? null : (int)code.Method.MethodIndex;
                if (!db.Profile && db.Target == null && code.Method is { } managed
                    && managed.MethodModuleFile is { } module && module.PdbSignature != Guid.Empty)
                    db.Evidence("sourceMapV1", new SourceEvidence(key, depth, module.PdbSignature.ToString("N"),
                        module.PdbAge, managed.MethodToken, code.ILOffset));
                Frame(key, depth++, methodId, code.ModuleName, code.FullMethodName, code.Address);
            }
            EndStack(key, depth);
        }
    }

    internal bool BeginStack(int key) => _stacks.Add(key);

    internal void Frame(
        int key,
        int depth,
        int? methodId,
        string? module,
        string? name,
        ulong address
    )
    {
        if (methodId is int method && _methods.Add(method))
            db.Add("methods", new MethodRow(id, method, module, name));
        db.Add(
            "stackFrames",
            new FrameRow(id, key, depth, methodId, module, name, address.ToString("X"))
        );
    }

    internal void EndStack(int key, int depth) => db.Add("stacks", new StackRow(id, key, depth));

    internal void Sample(bool kernel, SampleRow sample)
    {
        _cpu |= kernel;
        db.Add(kernel ? "cpuSamples" : "threadSamples", sample);
    }

    internal void Module(int pid, long module, string name) => _modules[(pid, module)] = name;

    private bool _incompleteJit;

    internal void Start(int pid, int runtime, long method, long time, string name)
    {
        if (!_compilations.TryAdd((pid, runtime, method), (time, name)))
        {
            _compilations.Remove((pid, runtime, method));
            _incompleteJit = true;
        }
    }

    internal void Stop(int pid, int runtime, long method, int tid, long module, long time,
        MethodLoadUnloadVerboseTraceData? version = null)
    {
        // Module loads without a preceding JIT event can be precompiled methods.
        if (!_compilations.Remove((pid, runtime, method), out var jit))
            return;
        if (time < jit.Start)
        {
            _incompleteJit = true;
            return;
        }
        if (db.Target == null && version != null)
            db.Evidence("jitDetailsV1", new Compilation(id, pid, tid, module,
                _modules.GetValueOrDefault((pid, module)), jit.Name, jit.Start, time, time - jit.Start,
                runtime, method, version.ReJITID, version.MethodToken, version.MethodSize, Tier(version)));
        db.Add(
            "jit",
            new JitRow(
                id,
                pid,
                tid,
                module,
                _modules.GetValueOrDefault((pid, module)),
                jit.Name,
                jit.Start,
                time,
                time - jit.Start
            )
        );
    }

    internal void Complete(TraceLog log)
    {
        if (db.Wants("modules"))
            foreach (var m in log.ModuleFiles)
                db.Add("modules", new ModuleRow(id, (int)m.ModuleFileIndex, m.Name));
        Finish();
    }

    internal void Finish()
    {
        if (!_cpu && !db.Profile)
            db.Add(
                "diagnostics",
                new DiagnosticRow(
                    "cpuSamples",
                    "No kernel sampled profile records. Use threadSamples for sampled thread time, not CPU utilization."
                )
            );
        if (_incompleteJit || _compilations.Count > 0)
            db.Add(
                "diagnostics",
                new DiagnosticRow("jit", "Incomplete JIT intervals were excluded.")
            );
    }
}
