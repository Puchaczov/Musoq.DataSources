using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class HeapTests
{
    [TestMethod]
    public void LinuxRuntimeRequiresAnExactNonemptyGnuBuildId()
    {
        using var elf = new MemoryStream(new byte[256]);
        using var writer = new BinaryWriter(elf);
        writer.Write("\u007fELF\u0002\u0001"u8);
        elf.Position = 32;
        writer.Write(64L);
        elf.Position = 54;
        writer.Write((ushort)56);
        writer.Write((ushort)1);
        elf.Position = 64;
        writer.Write(4);
        elf.Position = 72;
        writer.Write(128L);
        elf.Position = 96;
        writer.Write(36L);
        elf.Position = 128;
        writer.Write(0);
        writer.Write(1);
        writer.Write(1);
        writer.Write(0);
        writer.Write(4);
        writer.Write(3);
        writer.Write(3);
        writer.Write("GNU\0"u8);
        writer.Write(new byte[] { 1, 2, 3 });
        bool Matches(params byte[] id)
        {
            elf.Position = 0;
            return HeapReader.MatchesBuildId(elf, id);
        }
        Assert.IsTrue(Matches(1, 2, 3));
        Assert.IsFalse(Matches(1, 2, 4));
        Assert.IsFalse(Matches(1, 2));
        Assert.IsFalse(Matches());
        elf.Position = 156;
        writer.Write("XYZ\0"u8);
        Assert.IsFalse(Matches(1, 2, 3));
    }

    [TestMethod]
    public void DominatorsMatchIndependentReachabilityAfterRemovingEachVertex()
    {
        var random = new Random(122);
        for (int trial = 0; trial < 100; trial++)
        {
            int[][] edges = Enumerable
                .Range(0, 14)
                .Select(_ => Enumerable.Range(1, 13).Where(_ => random.Next(6) == 0).ToArray())
                .ToArray();
            var idom = Dominators.Compute(edges, default);
            HashSet<int> Reach(int excluded)
            {
                var visited = new HashSet<int>();
                var pending = new Stack<int>();
                pending.Push(0);
                while (pending.TryPop(out int node))
                    if (node != excluded && visited.Add(node))
                        foreach (int child in edges[node])
                            pending.Push(child);
                return visited;
            }
            var reachable = Reach(-1);
            for (int i = 1; i < edges.Length; i++)
            {
                Assert.AreEqual(reachable.Contains(i), idom[i] >= 0);
                var remaining = Reach(i);
                foreach (var target in reachable)
                {
                    var current = target;
                    for (int step = 0; current != i && current != 0 && step < edges.Length; step++)
                        current = idom[current];
                    Assert.AreEqual(!remaining.Contains(target), current == i);
                }
            }
        }
    }

    [TestMethod]
    public void LongChainsUseBoundedCallStack()
    {
        var edges = Enumerable
            .Range(0, 50000)
            .Select(i => i == 49999 ? Array.Empty<int>() : new[] { i + 1 })
            .ToArray();
        Assert.AreEqual(49998, Dominators.Compute(edges, default)[49999]);
    }

    [TestMethod]
    public void MissingEdgeSuppressesRetentionTotals()
    {
        using var store = Store.Temporary(default);
        store.Add("heaps", new HeapRow(1, "synthetic", true));
        store.Add("objects", new ObjectRow(1, 1, "owner", 10, "Gen2"));
        store.Add("roots", new RootRow(1, 1, "stack"));
        store.Add("references", new ReferenceRow(1, 1, 2, null, false));
        Retention.Analyze(store);
        Assert.AreEqual(0L, store.Counts()["dominators"]);
        Assert.AreEqual(1L, store.Counts()["diagnostics"]);
    }

    [TestMethod]
    public void RetainedPopulationGrowthDisappearsAfterRemovingStrongLink()
    {
        static long Retained(bool hold)
        {
            using var db = Store.Temporary(default);
            db.Add("heaps", new HeapRow(1, "synthetic", true));
            db.Add("roots", new RootRow(1, 1, "stack"));
            db.Add("objects", new ObjectRow(1, 1, "Cache", 32, "Gen2"));
            for (int i = 2; i <= 101; i++)
            {
                db.Add("objects", new ObjectRow(1, i, "Buffer", 1024, "Gen2"));
                if (hold)
                    db.Add("references", new ReferenceRow(1, 1, i, "Item", false));
            }
            Retention.Analyze(db);
            return db.Rows<DominatorRow>(Relation.Find("dominators"))
                .Single(d => d.Address == 1)
                .RetainedBytes;
        }
        Assert.AreEqual(32L, Retained(false));
        Assert.AreEqual(102432L, Retained(true));
        Assert.AreEqual(32L, Retained(false));
    }

    internal static void Populate(Store db)
    {
        db.Add("heaps", new HeapRow(1, "synthetic", true));
        db.Add("segments", new SegmentRow(1, 1, 100, "Generation2"));
        for (int i = 1; i <= 5; i++)
            db.Add(
                "objects",
                new ObjectRow(1, i, i == 1 ? "Owner" : "Item", i * 10, "Generation2")
            );
        db.Add("roots", new RootRow(1, 1, "Stack"));
        db.Add("handles", new HandleRow(1, 100, 5, "WeakShort", false, null));
        db.Add("handles", new HandleRow(1, 101, 2, "Dependent", false, 4));
        db.Add("references", new ReferenceRow(1, 1, 2, "Left", false));
        db.Add("references", new ReferenceRow(1, 1, 3, "Right", false));
        db.Add("references", new ReferenceRow(1, 2, 4, "dependent handle", true));
        db.Add("references", new ReferenceRow(1, 3, 4, "Shared", false));
        db.Add("references", new ReferenceRow(1, 4, 1, "Cycle", false));
        HeapReader.Summarize(db);
        Retention.Analyze(db);
    }

    [TestMethod]
    public void SyntheticHeapRoundTripsWithoutRecordingAnyProcess()
    {
        using var original = Store.Temporary(default);
        Populate(original);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".midx");
        try
        {
            Store.WriteIndex(path, false, default, Populate);
            using var index = Store.Read(path, default);
            foreach (var r in Relation.All.Where(r => r.Heap))
                CollectionAssert.AreEquivalent(
                    original.Rows<object>(r).ToArray(),
                    index.Rows<object>(r).ToArray(),
                    r.Name
                );
            var dom = index
                .Rows<DominatorRow>(Relation.Find("dominators"))
                .ToDictionary(d => d.Address);
            Assert.AreEqual(100L, dom[1].RetainedBytes);
            Assert.AreEqual(4, dom[1].DominatedObjectCount);
            Assert.AreEqual(1L, dom[4].ImmediateDominator);
            Assert.IsFalse(dom.ContainsKey(5));
            using var paths = InstanceCreatorHelpers.CompileForExecution(
                $"select Address from #dotnet.retentionPath(r'{path}',4) order by Depth",
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            );
            var chain = paths.Run().ToList();
            Assert.AreEqual(3, chain.Count);
            Assert.AreEqual(1L, chain[0].ReadValue(0));
            Assert.AreEqual(4L, chain[2].ReadValue(0));
            var items = index
                .Rows<TypeRow>(Relation.Find("types"))
                .Single(t => t.TypeName == "Item");
            Assert.AreEqual(140L, items.TotalBytes);
            Assert.AreEqual(4L, items.ObjectCount);
            using var query = InstanceCreatorHelpers.CompileForExecution(
                $"select o.TypeName from #dotnet.objects(r'{path}') o inner join #dotnet.references(r'{path}') e "
                    + "on o.RuntimeId=e.RuntimeId and o.Address=e.TargetAddress where e.SourceAddress=1",
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            );
            Assert.AreEqual(2, query.Run().Count());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
