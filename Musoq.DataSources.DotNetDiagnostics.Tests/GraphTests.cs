using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class GraphTests
{
    private static void AddGraph(Store db, int[][] graph, int runtime = 1)
    {
        db.Add("heaps", new HeapRow(runtime, "fixture", true));
        for (int i = 1; i < graph.Length; i++)
            db.Add("objects", new ObjectRow(runtime, i, "Node", i * 10L, "Gen2"));
        foreach (int root in graph[0])
            db.Add("roots", new RootRow(runtime, root, "Strong"));
        for (int i = 1; i < graph.Length; i++)
            foreach (int target in graph[i])
                db.Add("references", new ReferenceRow(runtime, i, target, "Edge" + i, false));
    }

    // Independently recompute reachability after deleting each object.
    private static void Verify(int[][] graph)
    {
        using var db = Store.Temporary(default);
        AddGraph(db, graph);
        Retention.Analyze(db);
        HashSet<int> Reach(int excluded)
        {
            var live = new HashSet<int> { 0 };
            while (true)
            {
                var next = live.SelectMany(i => graph[i])
                    .Where(i => i != excluded && !live.Contains(i))
                    .ToArray();
                if (next.Length == 0)
                    return live;
                live.UnionWith(next);
            }
        }
        var all = Reach(-1);
        var rows = db.Rows<DominatorRow>(Relation.Find("dominators"))
            .ToDictionary(d => (int)d.Address);
        Assert.AreEqual(all.Count - 1, rows.Count);
        foreach (int n in all.Where(n => n != 0))
        {
            var removed = all.Except(Reach(n)).ToArray();
            Assert.AreEqual(removed.Length, rows[n].DominatedObjectCount);
            Assert.AreEqual(removed.Sum(i => 10L * i), rows[n].RetainedBytes);
            var candidates = all.Where(i => i != 0 && i != n && !Reach(i).Contains(n)).ToArray();
            var parent = candidates.SingleOrDefault(i =>
                candidates.All(j => i == j || !Reach(j).Contains(i))
            );
            Assert.AreEqual(parent == 0 ? (long?)null : parent, rows[n].ImmediateDominator);
        }
    }

    [DataTestMethod]
    [DataRow("1;")]
    [DataRow("1;2;3;")]
    [DataRow("1;2,3;4;4;")]
    [DataRow("1,2;3;3;")]
    [DataRow("1;2;1")]
    [DataRow("1;;3;2")]
    [DataRow("1;1")]
    [DataRow("1;2,2;")]
    [DataRow("1,1;2;")]
    [DataRow("1;2,3;4;5;5;2")]
    public void KnownGraph(string edges) =>
        Verify(
            edges
                .Split(';')
                .Select(group =>
                    group
                        .Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(int.Parse)
                        .ToArray()
                )
                .ToArray()
        );

    [DataTestMethod]
    [DataRow(31, 0.04)]
    [DataRow(29, 0.12)]
    [DataRow(53, 0.25)]
    [DataRow(73, 0.60)]
    public void RandomGraph(int seed, double probability)
    {
        var random = new Random(seed);
        for (int test = 0; test < 10; test++)
        {
            int[][] graph = Enumerable
                .Range(0, 14)
                .Select(_ =>
                    Enumerable.Range(1, 13).Where(_ => random.NextDouble() < probability).ToArray()
                )
                .ToArray();
            graph[0] = [1, 2];
            Verify(graph);
        }
    }

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(1023)]
    [DataRow(1024)]
    [DataRow(1025)]
    [DataRow(1600)]
    public void BoundedChain(int length)
    {
        using var db = Store.Temporary(default);
        AddGraph(
            db,
            Enumerable
                .Range(0, length + 1)
                .Select(i => i == length ? Array.Empty<int>() : new[] { i + 1 })
                .ToArray()
        );
        Retention.Analyze(db);
        var path = db.Rows<PathRow>(Relation.Find("retentionPath"), address: length).ToArray();
        Assert.AreEqual(Math.Min(1024, length), path.Length);
        Assert.AreEqual(length - path.Length, path[0].Depth);
        Assert.AreEqual((long)length, path[^1].Address);
        Assert.AreEqual(length == 1 ? "Strong" : "Edge" + (length - 1), path[^1].ReferenceName);
    }

    [TestMethod]
    public void AddressesAreRuntimeLocal()
    {
        using var db = Store.Temporary(default);
        AddGraph(
            db,
            [
                [1],
                [2],
                [],
            ],
            1
        );
        AddGraph(
            db,
            [
                [2],
                [],
                [1],
            ],
            2
        );
        Retention.Analyze(db);
        var rows = db.Rows<PathRow>(Relation.Find("retentionPath"), address: 2).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 1, 2 }, rows.Select(r => r.RuntimeId).ToArray());
        Assert.AreEqual(0, rows[^1].Depth);
    }

    [TestMethod]
    public void ShortestPathUsesDirectField()
    {
        using var db = Store.Temporary(default);
        AddGraph(
            db,
            [
                [1],
                [2, 3],
                [3],
                [],
            ]
        );
        Retention.Analyze(db);
        var target = db.Rows<PathRow>(Relation.Find("retentionPath"), address: 3).Last();
        Assert.AreEqual(1, target.Depth);
        Assert.AreEqual("Edge1", target.ReferenceName);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DependentTargetRequiresReachableOwner(bool live)
    {
        using var db = Store.Temporary(default);
        AddGraph(
            db,
            [
                [1],
                [],
                [],
                [],
            ]
        );
        db.Add("handles", new HandleRow(1, 20, 3, "Weak", false, null));
        db.Add("references", new ReferenceRow(1, live ? 1 : 2, 3, "dependent handle", true));
        Retention.Analyze(db);
        Assert.AreEqual(
            live,
            db.Rows<DominatorRow>(Relation.Find("dominators")).Any(d => d.Address == 3)
        );
    }

    [TestMethod]
    public void OverflowIsRejected()
    {
        using var db = Store.Temporary(default);
        AddGraph(
            db,
            [
                [1],
                [],
            ]
        );
        db.Add("objects", new ObjectRow(1, 2, "huge", long.MaxValue, "Gen2"));
        db.Add("references", new ReferenceRow(1, 1, 2, null, false));
        Assert.ThrowsException<OverflowException>(() => Retention.Analyze(db));
    }

    [TestMethod]
    public void RootlessGraphIsIncomplete()
    {
        using var db = Store.Temporary(default);
        AddGraph(
            db,
            [
                [],
                [1],
            ]
        );
        Retention.Analyze(db);
        Assert.AreEqual(1L, db.Counts()["diagnostics"]);
        Assert.AreEqual(0L, db.Counts()["dominators"]);
    }

    [DataTestMethod]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(0, 0)]
    public void RejectUnsupportedElfLayout(int width, int endian)
    {
        using var file = new MemoryStream([127, 69, 76, 70, (byte)width, (byte)endian]);
        Assert.IsFalse(HeapReader.MatchesBuildId(file, [1, 2, 3]));
    }
}
