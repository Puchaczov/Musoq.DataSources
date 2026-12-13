using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class InvestigationTests
{
    [DataTestMethod]
    [DataRow("missing.nettrace", "existing file")]
    [DataRow("broken.midx", "Rebuild the index")]
    [DataRow("short.nettrace", "complete EventPipe")]
    [DataRow("unsupported.gcdump", "complete heap dump")]
    public void ActionableFailure(string name, string hint)
    {
        using var f = new Fixture();
        var path = f.FilePath(name);
        if (!name.StartsWith("missing"))
            File.WriteAllText(path, "bad");
        var error = Assert.ThrowsException<Musoq.Evaluator.Exceptions.QueryExecutionException>(() =>
            Fixture.Query($"select * from #dotnet.diagnostics(r'{path}')")
        );
        StringAssert.Contains(error.Message, "DOTNET.CaptureRead");
        StringAssert.Contains(error.Message, hint);
        Assert.IsFalse(error.Message.Contains(path));
    }

    [DataTestMethod]
    [DataRow("", "Leaf=2;Parent=2")]
    [DataRow("where f.Depth=0", "Leaf=2")]
    public void SampleAttribution(string filter, string expected)
    {
        using var f = new Fixture();
        var path = f.Index(db =>
        {
            var row = new SampleRow("t", 1, 2, 5, 7, null, "Leaf");
            db.Add("threadSamples", row);
            db.Add("threadSamples", row with { TimestampUs = 7 });
            db.Add("stackFrames", new FrameRow("t", 7, 0, 1, "m", "Leaf", "1"));
            db.Add("stackFrames", new FrameRow("t", 7, 1, 2, "m", "Parent", "2"));
            db.Add("stackFrames", new FrameRow("other", 7, 0, 1, "m", "Wrong", "3"));
        });
        var rows = Fixture.Query(
            $"select f.MethodName, Count(1) from #dotnet.threadSamples(r'{path}') s inner join #dotnet.stackFrames(r'{path}') f on s.TraceId=f.TraceId and s.StackId=f.StackId {filter} group by f.MethodName order by f.MethodName"
        );
        Assert.AreEqual(expected, string.Join(";", rows.Select(r => $"{r[0]}={r[1]}")));
    }
}
