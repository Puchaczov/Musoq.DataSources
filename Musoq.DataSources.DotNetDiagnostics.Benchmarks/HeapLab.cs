using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed class RetainedBlock
{
    internal readonly byte[] Buffer = new byte[32768];
}

internal sealed class ForgottenSubscriber
{
    internal void OnChange() => GC.KeepAlive(this);
}

internal sealed class Publisher
{
    internal event Action? Changed;

    internal void Raise() => Changed?.Invoke();
}

internal sealed class CacheEntryLab;

internal sealed class LabLoadContext() : AssemblyLoadContext(isCollectible: true);

internal sealed class SharedPayload;

internal sealed record Branch(SharedPayload Value);

internal sealed record Both(Branch Left, Branch Right);

internal sealed class CycleNode
{
    internal CycleNode? Next;
}

internal static class HeapLab
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Build(string scenario, bool problem)
    {
        switch (scenario)
        {
            case "MemoryRetention":
                var blocks = Enumerable.Range(0, 8).Select(_ => new RetainedBlock()).ToArray();
                return problem ? blocks : new WeakReference(blocks);
            case "EventHandlerLeak":
                var source = new Publisher();
                for (int i = 0; i < 8; i++)
                {
                    var listener = new ForgottenSubscriber();
                    source.Changed += listener.OnChange;
                    if (!problem)
                        source.Changed -= listener.OnChange;
                }
                source.Raise();
                return source;
            case "UnboundedCache":
                var cache = new Dictionary<int, CacheEntryLab>();
                for (int i = 0; i < 64; i++)
                    cache[problem ? i : i % 4] = new CacheEntryLab();
                return cache;
            case "DynamicAssemblyRetention":
                var context = new LabLoadContext();
                context.LoadFromAssemblyPath(typeof(HeapLab).Assembly.Location);
                if (problem)
                    return context;
                context.Unload();
                return new WeakReference(context);
            case "SharedGraph":
                var data = new SharedPayload();
                var graph = new Both(new Branch(data), new Branch(data));
                return problem ? graph : new WeakReference(graph);
            case "CyclicReferences":
                var first = new CycleNode();
                first.Next = new CycleNode { Next = first };
                return problem ? first : new WeakReference(first);
            default:
                throw new ArgumentException(nameof(scenario));
        }
    }

    internal static void Hold(string scenario, bool problem)
    {
        var owner = Build(scenario, problem);
        for (int i = 0; i < 4; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        if (owner is WeakReference weak && weak.IsAlive)
            throw new InvalidOperationException("Control remained alive");
        File.WriteAllText("ready", "");
        for (int i = 0; i < 600 && !File.Exists("done"); i++)
            Thread.Sleep(100);
        GC.KeepAlive(owner);
    }

    internal static void Validate(Store db, string scenario)
    {
        var objects = db.Rows<ObjectRow>(Relation.Find("objects")).ToDictionary(o => o.Address);
        var dom = db.Rows<DominatorRow>(Relation.Find("dominators")).ToDictionary(o => o.Address);
        var paths = db.Rows<PathRow>(Relation.Find("retentionPath")).ToDictionary(o => o.Address);
        var edges = db.Rows<ReferenceRow>(Relation.Find("references")).ToArray();
        var roots = db.Rows<RootRow>(Relation.Find("roots"))
            .Select(r => r.ObjectAddress)
            .ToHashSet();
        if (dom.Count == 0)
            throw new InvalidDataException("Incomplete graph");

        long Single(string type) => objects.Values.Single(o => o.TypeName == type).Address;
        if (scenario == "SharedGraph")
        {
            var shared = Single(nameof(SharedPayload));
            if (
                dom[shared].ImmediateDominator != Single(nameof(Both))
                || edges.Count(e => e.TargetAddress == shared) != 2
            )
                throw new InvalidDataException("Shared attribution");
        }
        if (scenario == "CyclicReferences")
        {
            var nodes = objects
                .Values.Where(o => o.TypeName == nameof(CycleNode))
                .OrderBy(o => paths[o.Address].Depth)
                .ToArray();
            if (
                nodes.Length != 2
                || dom[nodes[0].Address].RetainedBytes != nodes.Sum(o => o.SizeBytes)
                || !edges.Any(e =>
                    e.SourceAddress == nodes[1].Address && e.TargetAddress == nodes[0].Address
                )
            )
                throw new InvalidDataException("Cycle attribution");
        }
        foreach (
            var target in objects.Values.Where(o =>
                o.TypeName
                    is nameof(RetainedBlock)
                        or nameof(ForgottenSubscriber)
                        or nameof(CacheEntryLab)
                        or nameof(LabLoadContext)
                        or nameof(SharedPayload)
                        or nameof(CycleNode)
            )
        )
        {
            var path = paths[target.Address];
            if (
                target.TypeName == nameof(RetainedBlock)
                && dom[target.Address].RetainedBytes < 32768
            )
                throw new InvalidDataException("Buffer missing");
            var publisher = false;
            while (path.ParentAddress is long parent)
            {
                if (paths[parent].Depth + 1 != path.Depth)
                    throw new InvalidDataException("Path depth");
                path = paths[parent];
                publisher |= path.TypeName == nameof(Publisher);
            }
            if (
                !roots.Contains(path.Address)
                || (target.TypeName == nameof(ForgottenSubscriber) && !publisher)
            )
                throw new InvalidDataException("Ownership path");
        }
    }
}
