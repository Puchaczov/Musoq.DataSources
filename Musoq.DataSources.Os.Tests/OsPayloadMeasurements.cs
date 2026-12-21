using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Os.Files;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public sealed class OsPayloadMeasurements
{
    private static readonly byte[] Image = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    [TestMethod]
    public void CompiledReads()
    {
        var root = Directory.CreateTempSubdirectory("os-payload-");
        try
        {
            for (var i = 0; i < 128; i++) File.WriteAllBytes(Path.Combine(root.FullName, $"{i:D3}.png"), Image);
            var binary = Path.Combine(root.FullName, "raw.bin");
            File.WriteAllBytes(binary, new byte[1024 * 1024]);
            var source = $" from os.files('{root.FullName.Replace('\\', '/')}', false) f";
            const string filter = " where f.Extension = '.png'";
            foreach (var (name, sql, count) in new[]
                     {
                         ("name", "select f.Name" + source, 129),
                         ("size", "select f.Length" + source, 129),
                         ("filter", "select f.Name" + source + filter, 128),
                         ("metadata", "select f.AllMetadataJson()" + source + filter, 128),
                         ("ordered", "select f.AllMetadataJson()" + source + filter + " order by f.Name take 2", 2)
                     })
            {
                using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new OsSchemaProvider());
                Console.WriteLine("begin," + name);
                var rows = query.Run().ToArray();
                Assert.AreEqual(count, rows.Length);
                if (name == "size")
                    Assert.AreEqual(128L * Image.Length + 1024 * 1024, rows.Sum(r => r.GetValue<long>(0)));
                else if (name is "metadata" or "ordered")
                    Assert.IsTrue(rows.All(r => r.GetValue<string>(0)?.Contains("PNG") == true));
                else
                    Assert.AreEqual(name == "name", rows.Any(r => r.GetValue<string>(0) == "raw.bin"));
                long Read(bool first)
                {
                    long total = 0;
                    foreach (var row in query.Run())
                    {
                        if (name == "size") _ = row.GetValue<long>(0);
                        else _ = row.GetValue<string>(0);
                        total++;
                        if (first) break;
                    }
                    return total;
                }
                ProviderMeasurement.Run($"os-{name}-first", () => Read(true), 1, 5);
                ProviderMeasurement.Run($"os-{name}", () => Read(false), count, 5);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void MetadataOnlyOpensAtDemandAndRetainsNoHandle()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Image);
            var first = new FileEntity(new FileInfo(path), Path.GetDirectoryName(path)!);
            var second = new FileEntity(new FileInfo(path), Path.GetDirectoryName(path)!);
            var metadata = first.Metadata;
            Assert.IsTrue(metadata.Count > 0);
            File.WriteAllText(path, "not an image");
            Assert.IsNull(new OsLibrary().AllMetadataJson(second));
            File.Delete(path);
            Assert.AreSame(metadata, first.Metadata);
            Assert.AreEqual(Path.GetFileName(path), second.Name);
            Assert.Throws<FileNotFoundException>(() => _ = second.Metadata);
        }
        finally { File.Delete(path); }
    }
}
