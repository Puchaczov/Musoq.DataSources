using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class ExecutionTests
{
    [DataTestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(10, true)]
    [DataRow(2048, true)]
    public void RecursiveFrames(int depth, bool resolved)
    {
        using var db = Store.Temporary(default);
        var r = new ExecutionReader("t", db);
        Assert.IsTrue(r.BeginStack(1));
        for (int i = 0; i < depth; i++)
            r.Frame(
                1,
                i,
                resolved ? 2 : null,
                null,
                resolved ? "Run" : null,
                ulong.MaxValue - (ulong)i
            );
        r.EndStack(1, depth);
        Assert.IsFalse(r.BeginStack(1));
        Assert.AreEqual(depth, db.Rows<StackRow>(Relation.Find("stacks")).Single().FrameCount);
        Assert.AreEqual(resolved ? 1L : 0L, db.Counts()["methods"]);
        var frames = db.Rows<FrameRow>(Relation.Find("stackFrames"))
            .OrderBy(f => f.Depth)
            .ToArray();
        Assert.AreEqual(depth, frames.Length);
        if (depth > 0)
            Assert.AreEqual("FFFFFFFFFFFFFFFF", frames[0].AddressHex);
        CollectionAssert.AreEqual(
            Enumerable.Range(0, depth).ToArray(),
            frames.Select(f => f.Depth).ToArray()
        );
    }

    [TestMethod]
    public void StacksShareOneMethod()
    {
        using var db = Store.Temporary(default);
        var r = new ExecutionReader("t", db);
        foreach (var key in new[] { 1, 2 })
        {
            Assert.IsTrue(r.BeginStack(key));
            r.Frame(key, 0, 3, "Module", "Run", 1);
            r.EndStack(key, 1);
        }
        Assert.AreEqual(1L, db.Counts()["methods"]);
        Assert.AreEqual(2L, db.Counts()["stackFrames"]);
    }

    [DataTestMethod]
    [DataRow(0, 0)]
    [DataRow(0, 3)]
    [DataRow(2, 0)]
    [DataRow(1, 4)]
    public void SamplingCategories(int kernel, int thread)
    {
        using var db = Store.Temporary(default);
        var r = new ExecutionReader("t", db);
        for (int i = 0; i < kernel + thread; i++)
            r.Sample(i < kernel, new SampleRow("t", 1, 2, 3, null, null, null));
        r.Finish();
        Assert.AreEqual((long)kernel, db.Counts()["cpuSamples"]);
        Assert.AreEqual((long)thread, db.Counts()["threadSamples"]);
        Assert.AreEqual(
            kernel == 0,
            db.Rows<DiagnosticRow>(Relation.Find("diagnostics"))
                .Any(d => d.Relation == "cpuSamples")
        );
    }

    [DataTestMethod]
    [DataRow(2, 1, 1)]
    [DataRow(1, 2, 1)]
    [DataRow(1, 1, 2)]
    public void IndependentJits(int pid, int runtime, int method)
    {
        using var db = Store.Temporary(default);
        var r = new ExecutionReader("t", db);
        r.Module(1, 7, "A");
        r.Module(2, 7, "B");
        r.Start(1, 1, 1, 3, "X");
        r.Start(pid, runtime, method, 4, "Y");
        r.Stop(1, 1, 1, 4, 7, 5);
        r.Stop(pid, runtime, method, 9, 7, 14);
        var rows = db.Rows<JitRow>(Relation.Find("jit")).ToDictionary(j => j.MethodName);
        Assert.AreEqual(2L, rows["X"].DurationUs);
        Assert.AreEqual(10L, rows["Y"].DurationUs);
        Assert.AreEqual(pid == 2 ? "B" : "A", rows["Y"].ModuleName);
    }

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public void Recompilation(int rounds)
    {
        using var db = Store.Temporary(default);
        var r = new ExecutionReader("t", db);
        for (int i = 0; i < rounds; i++)
        {
            r.Start(1, 1, 1, i, "X");
            r.Stop(1, 1, 1, 4, 7, i + 1);
        }
        Assert.AreEqual(
            rounds,
            db.Rows<JitRow>(Relation.Find("jit"))
                .Count(x => x.ModuleName == null && x.DurationUs == 1)
        );
    }

    [DataTestMethod]
    [DataRow("unfinished")]
    [DataRow("overlap")]
    [DataRow("reversed")]
    public void IncompleteJit(string error)
    {
        using var db = Store.Temporary(default);
        var r = new ExecutionReader("t", db);
        r.Start(1, 1, 1, 10, "X");
        if (error == "overlap")
            r.Start(1, 1, 1, 11, "X");
        if (error != "unfinished")
            r.Stop(1, 1, 1, 4, 7, error == "reversed" ? 9 : 15);
        r.Finish();
        Assert.AreEqual(0L, db.Counts()["jit"]);
        Assert.IsTrue(
            db.Rows<DiagnosticRow>(Relation.Find("diagnostics")).Any(d => d.Relation == "jit")
        );
    }
}
