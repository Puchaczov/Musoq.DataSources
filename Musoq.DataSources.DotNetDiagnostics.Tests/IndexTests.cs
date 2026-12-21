using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class IndexTests
{
    [TestMethod]
    public void SyntheticIndexIsPortableAndPreservesDuplicatesNullsAndPayloadSelection()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".midx");
        try
        {
            Store.WriteIndex(path, false, default, db =>
            {
                var sample = new SampleRow("fixture", 10, 2, 7, null, "sample", null);
                db.Add("threadSamples", sample);
                db.Add("threadSamples", sample);
                db.Add("threadSamples", sample with { ProcessId = 11 });
                db.Add(
                    "eventPayloads",
                    new PayloadRow("fixture", 1, "sample", "start", "id", "23")
                );
            });
            Assert.ThrowsException<IOException>(() =>
                Store.WriteIndex(path, false, default, _ => { })
            );
            Assert.ThrowsException<InvalidDataException>(() =>
                Store.WriteIndex(path, true, default, _ => throw new InvalidDataException())
            );
            using var cancel = new CancellationTokenSource();
            Assert.ThrowsException<OperationCanceledException>(() =>
                Store.WriteIndex(path, true, cancel.Token, _ => cancel.Cancel())
            );
            var moved = path + ".midx";
            File.Move(path, moved);
            path = moved;
            using var db = Store.Read(path, default);
            Assert.AreEqual(3L, db.Counts()["threadSamples"]);
            Assert.IsFalse(
                db.Rows<PayloadRow>(
                        Relation.Find("eventPayloads"),
                        new ReadOptions(new Selection("sample", "start", "other"), [])
                    )
                    .Any()
            );
            using var query = InstanceCreatorHelpers.CompileForExecution(
                $"select s.MethodName,s.TimestampUs from #dotnet.threadSamples(r'{path}') s where s.ProcessId = 10",
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            );
            var rows = query.Run().ToList();
            Assert.AreEqual(2, rows.Count);
            Assert.IsNull(rows[0].ReadValue(0));
            Assert.AreEqual(7L, rows[1].ReadValue(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [DataTestMethod]
    [DataRow(".nettrace", "Nettrace", "Truncated")]
    [DataRow(".gcdump", "summary", "process dump")]
    public void IncompleteOrUnsupportedInputCannotPublishAnIndex(
        string extension,
        string content,
        string message
    )
    {
        var folder = Directory.CreateTempSubdirectory("diagnostics-negative-");
        try
        {
            var path = Path.Combine(folder.FullName, "sample" + extension);
            File.WriteAllText(path, content);
            var error = Assert.ThrowsException<InvalidDataException>(() =>
                Store.Index(path, path + ".midx", false, null, default)
            );
            StringAssert.Contains(error.Message, message);
            Assert.AreEqual(1, folder.GetFiles().Length);
            Assert.ThrowsException<InvalidDataException>(() => Store.Read(path, default));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestMethod]
    public void InvalidIndexIsRejected()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".midx");
        try
        {
            File.WriteAllText(file, "broken");
            Assert.ThrowsException<InvalidDataException>(() => Store.Read(file, default));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
