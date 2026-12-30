using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Interpreters;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public sealed class BinaryFileExecutionTests
{
    [TestMethod]
    public void OnlyFileEnumerationAllowsConcurrentProcessingOfSuppliedRows()
    {
        var schema = new OsSchema();
        foreach (var name in new[] { "file", "files", "directories", "dlls" })
        {
            var identity = new SourceIdentity("os", "f", "f", name);
            var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: SourceExecutionPlan.Empty(identity));
            var descriptor = schema.DescribeSource(name, new(identity, context), ".", false);
            var expected = name == "files"
                ? SourceExecutionPermissions.ConcurrentRowProcessing
                : SourceExecutionPermissions.None;
            Assert.AreEqual(expected, descriptor.ExecutionPermissions, name);
        }
    }

    [TestMethod]
    public void CompiledBatchesRejectCompleteDamagedFilesAndKeepNoHandles()
    {
        var root = Directory.CreateTempSubdirectory("os-batches-");
        try
        {
            var path = root.FullName.Replace('\\', '/').Replace("'", "''");
            for (var index = 0; index < 205; index++)
            {
                byte[] data = index % 5 == 0 ? [0, 100, 1] : [0, 9, 255, 254];
                File.WriteAllBytes(Path.Combine(root.FullName, $"{index:D3}.bin"), data);
            }

            var sql = "binary Entry { Value: short be }; binary Batch { Items: Entry repeat until eof }; " +
                      $"select Count(*), Sum(ToInt64(x.Value)) from os.files('{path}', false) f " +
                      "cross apply Interpret<Batch>(f.GetFileBytes()) b cross apply b.Items x";
            using var strict = InstanceCreatorHelpers.CompileWithoutSettings(sql, new OsSchemaProvider());
            Assert.Throws<ParseException>(() => strict.Run().Single());
            using var tolerant = InstanceCreatorHelpers.CompileWithoutSettings(
                sql.Replace("Interpret<", "TryInterpret<"), new OsSchemaProvider());

            for (var run = 0; run < 2; run++)
            {
                var result = tolerant.Run().Single();
                Assert.AreEqual(328L, result.GetValue<long>(0));
                Assert.AreEqual(1148L, result.GetValue<long?>(1));
            }
        }
        finally
        {
            root.Delete(true);
        }
    }
}
