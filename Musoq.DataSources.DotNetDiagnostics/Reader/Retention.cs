namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal static class Retention
{
    internal static void Analyze(Store store)
    {
        if (
            store
                .Rows<DiagnosticRow>(Relation.Find("diagnostics"))
                .Any(r => r.Relation == "objects")
        )
        {
            Warn(store);
            return;
        }
        foreach (var heap in store.Rows<HeapRow>(Relation.Find("heaps")).ToArray())
            AnalyzeRuntime(store, heap.RuntimeId);
    }

    private static void Warn(Store db) =>
        db.Add(
            "diagnostics",
            new DiagnosticRow(
                "dominators",
                "Heap is incomplete or has missing roots or edges. Retention results are unavailable."
            )
        );

    private static void AnalyzeRuntime(Store db, int runtime)
    {
        var objects = db.Rows<ObjectRow>(Relation.Find("objects"))
            .Where(o => o.RuntimeId == runtime)
            .ToArray();
        var map = new Dictionary<long, int>(objects.Length);
        for (int i = 0; i < objects.Length; i++)
            map.Add(objects[i].Address, i + 1);
        int n = objects.Length + 1;
        var counts = new int[n];
        var edges = new int[n][];
        var labels = new string?[n][];
        bool missing = false;
        IEnumerable<(int Source, int Target, string? Label)> Links()
        {
            foreach (
                var root in db.Rows<RootRow>(Relation.Find("roots"))
                    .Where(r => r.RuntimeId == runtime)
            )
                if (map.TryGetValue(root.ObjectAddress, out int target))
                    yield return (0, target, root.RootKind);
                else
                    missing = true;
            foreach (
                var e in db.Rows<ReferenceRow>(Relation.Find("references"))
                    .Where(r => r.RuntimeId == runtime)
            )
                if (
                    map.TryGetValue(e.SourceAddress, out int from)
                    && map.TryGetValue(e.TargetAddress, out int to)
                )
                    yield return (from, to, e.ReferenceName);
                else
                    missing = true;
        }
        foreach (var link in Links())
            counts[link.Source]++;
        if (missing || counts[0] == 0)
        {
            Warn(db);
            return;
        }
        for (int i = 0; i < n; i++)
        {
            edges[i] = new int[counts[i]];
            labels[i] = new string?[counts[i]];
        }
        foreach (var (from, to, label) in Links())
        {
            int offset = --counts[from];
            edges[from][offset] = to;
            labels[from][offset] = label;
        }
        var dominator = db.Wants("dominators") ? Dominators.Compute(edges, db.Token) : null;
        var queue = new Queue<int>();
        var depth = Enumerable.Repeat(-1, n).ToArray();
        var order = new Stack<int>();
        var retained = new long[n];
        queue.Enqueue(0);
        depth[0] = 0;
        while (queue.TryDequeue(out int source))
        {
            db.Token.ThrowIfCancellationRequested();
            for (int j = 0; j < edges[source].Length; j++)
            {
                int target = edges[source][j];
                if (depth[target] >= 0)
                    continue;
                depth[target] = depth[source] + 1;
                queue.Enqueue(target);
                if (dominator != null)
                    order.Push(target);
                if (!db.Wants("retentionPath"))
                    continue;
                var obj = objects[target - 1];
                db.Add(
                    "retentionPath",
                    new PathRow(
                        runtime,
                        obj.Address,
                        obj.TypeName,
                        depth[target] - 1,
                        source == 0 ? null : objects[source - 1].Address,
                        labels[source][j]
                    )
                );
            }
        }
        // Every proper dominator is closer to the synthetic root on a shortest path.
        while (order.TryPop(out int v))
        {
            var obj = objects[v - 1];
            int parent = dominator![v];
            retained[v] = checked(retained[v] + obj.SizeBytes);
            counts[v]++;
            db.Add(
                "dominators",
                new DominatorRow(
                    runtime,
                    obj.Address,
                    parent == 0 ? null : objects[parent - 1].Address,
                    retained[v],
                    counts[v]
                )
            );
            retained[parent] = checked(retained[parent] + retained[v]);
            counts[parent] += counts[v];
        }
        db.Execute("create index if not exists pathAddress on retentionPath(Address,RuntimeId)");
    }
}
