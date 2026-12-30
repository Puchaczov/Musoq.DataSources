using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class RecipeTests
{
    internal static int Run(string name, string capture, string baseline, string heap)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Recipes", name + ".sql");
        var sql = File.ReadAllText(path)
            .Replace("'capture.midx'", "r'" + capture + "'")
            .Replace("'baseline.midx'", "r'" + baseline + "'")
            .Replace("'heap.midx'", "r'" + heap + "'");
        using var query = InstanceCreatorHelpers.CompileForExecution(
            sql,
            Guid.NewGuid().ToString(),
            new DotNetSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
        );
        var result = query.Run().ToList();
        if (name == "compare")
            Assert.IsTrue(Convert.ToDouble(result[0].ReadValue(3)) > 0);
        return result.Count;
    }

    [DataTestMethod]
    [DataRow("allocation-sites")]
    [DataRow("assemblies")]
    [DataRow("compare")]
    [DataRow("contention")]
    [DataRow("exceptions")]
    [DataRow("gc-overlap")]
    [DataRow("heap-owners")]
    [DataRow("heap-path")]
    [DataRow("hot-leaves")]
    [DataRow("inclusive-frames")]
    [DataRow("jit")]
    [DataRow("musoq-stacks")]
    [DataRow("operation-allocations")]
    [DataRow("slow-operations")]
    [DataRow("exception-sites")]
    [DataRow("heap-types")]
    [DataRow("workers")]
    public void ExecutePublishedRecipesAgainstControlledRecords(string recipe)
    {
        var root = Directory.CreateTempSubdirectory("diagnostics-sql-");
        try
        {
            var trace = Path.Combine(root.FullName, "test.midx");
            var baseline = Path.Combine(root.FullName, "base.midx");
            var heap = Path.Combine(root.FullName, "testheap.midx");
            Store.WriteIndex(heap, false, default, HeapTests.Populate);
            Store.WriteIndex(baseline, false, default, db =>
                db.Add(
                    "activities",
                    new SpanRow("a", 1, 2, 2, 2, "App", "Run", null, null, 1, 1, 5, 4)
                )
            );
            Store.WriteIndex(trace, false, default, db =>
            {
                var span = new SpanRow("b", 1, 2, 2, 2, "App", "Run", null, null, 1, 1, 15, 14);
                db.Add("activities", span);
                db.Add("contentions", span);
                db.Add("threadSamples", new SampleRow("b", 1, 2, 4, 1, "Musoq", "Sample"));
                db.Add("stackFrames", new FrameRow("b", 1, 0, 1, "Musoq", "Sample", "1"));
                db.Add("allocations", new AllocationRow("b", 1, 2, 2, "Item", 100, 1));
                db.Add("gcPauses", new PauseRow("b", 1, 1, 1, 2, "GC", 3, 6, 3));
                db.Add("jit", new JitRow("b", 1, 2, 1, "Musoq", "Sample", 1, 6, 5));
                db.Add("assemblies", new AssemblyRow("b", 1, 2, 1, "Musoq", "Loader/AssemblyLoad"));
                db.Add("exceptions", new ExceptionRow("b", 1, 2, 3, "Exception", 1, null));
                db.Add("threadPool", new WorkerRow("b", 1, 2, 4, "Start", 2, null));
            });
            if (recipe == "compare")
                VerifyAnalysis(trace, baseline);
            var export = Environment.GetEnvironmentVariable("MUSOQ_SYNTHETIC_INDEX_OUTPUT");
            if (recipe == "compare" && !string.IsNullOrEmpty(export))
            {
                Directory.CreateDirectory(export);
                File.Copy(trace, Path.Combine(export, "capture.midx"));
                File.Copy(baseline, Path.Combine(export, "baseline.midx"));
                File.Copy(heap, Path.Combine(export, "heap.midx"));
            }
            Assert.IsTrue(Run(recipe, trace, baseline, heap) > 0, recipe);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static void VerifyAnalysis(string trace, string baseline)
    {
        var image = typeof(RecipeTests).Assembly.Location;
        var folder = Path.Combine(AppContext.BaseDirectory, "Analysis");
        var files = Directory.GetFiles(folder, "*.sql");
        Assert.AreEqual(13, files.Length);
        foreach (var file in files)
        {
            var sql = string.Join("\n", File.ReadLines(file).Skip(1))
                .Replace("$capture", $"r'{trace}'").Replace("$baseline", $"r'{baseline}'")
                .Replace("$assembly", $"r'{image}'").Replace("$symbols", $"r'{Path.ChangeExtension(image, ".pdb")}'")
                .Replace("$method", "'Sample'").Replace("$pid", "1")
                .Replace("$startUs", "0").Replace("$endUs", "10");
            var rows = Fixture.Query(sql);
            if (Path.GetFileName(file) != "callers.sql")
                Assert.IsTrue(rows.Length > 0, Path.GetFileName(file));
        }
    }
}
