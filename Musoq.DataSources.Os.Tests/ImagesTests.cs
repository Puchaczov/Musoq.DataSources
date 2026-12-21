using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Os.Metadata;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;
using Musoq.Schema.DataSources;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public class ImagesTests
{
    static ImagesTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenDirectoryPointed_ShouldReturnItsMetadata()
    {
        var query = "select f.AllMetadataJson() from os.files('./Images', false) f";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);
    }

    [TestMethod]
    public void WhenImagePointed_ShouldReturnItsMetadata()
    {
        var query = "select FullName, DirectoryName, TagName, Description from os.metadata('./Images/IMG_2426.jpg') f";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(157, table.Count);
    }

    [TestMethod]
    public void MetadataChunks_BoundTheRowsFromOneFile()
    {
        var source = new ImageMetadataSource(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 100, 57 }, source.Chunks.Select(chunk => chunk.Count).ToArray());
    }

    [TestMethod]
    public async Task MetadataChunks_ObserveCancellationBetweenTagsInOneFile()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new ImageMetadataSource(cancellation.Token);
        var writer = new CancellingWriter(cancellation);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => source.WriteTo(writer));
        Assert.AreEqual(100, writer.RowsWritten);
    }

    private sealed class ImageMetadataSource(CancellationToken cancellationToken)
        : MetadataSource(Path.GetFullPath("./Images"), "IMG_2426.jpg", false, PathType.DirectoryOrFile, true,
            RuntimeV2TestContexts.CreateExecutionContext(cancellationToken))
    {
        public Task WriteTo(IChunkWriter<MetadataEntity> writer) => CollectChunksAsync(writer, writer.CancellationToken);
    }

    private sealed class CancellingWriter(CancellationTokenSource cancellation) : IChunkWriter<MetadataEntity>
    {
        public CancellationToken CancellationToken => cancellation.Token;

        public int RowsWritten { get; private set; }

        public void Write(IReadOnlyList<MetadataEntity> rows)
        {
            RowsWritten += rows.Count;
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public void WhenImagePointedWrongFile_ShouldNotThrow()
    {
        var query = "select FullName, DirectoryName, TagName, Description from os.metadata('./Files/File1.txt') f";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(0, table.Count);
    }

    [TestMethod]
    public void WhenGetMetadataWithDirectoryCalled_ShouldReturnMetadata()
    {
        var query = "select f.GetMetadata('Exif IFD0', 'Resolution Unit') from os.files('./Images', false) f";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);

        Assert.AreEqual("Inch", table[0].ReadValue(0));
        Assert.AreEqual("Inch", table[1].ReadValue(0));
    }

    [TestMethod]
    public void WhenGetMetadataCalled_ShouldReturnMetadata()
    {
        var query = "select f.GetMetadata('Resolution Unit') from os.files('./Images', false) f";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);

        Assert.AreEqual("Inch", table[0].ReadValue(0));
        Assert.AreEqual("Inch", table[1].ReadValue(0));
    }

    [TestMethod]
    public void WhenHasMetadataCalled_ShouldReturnTrue()
    {
        var query = "select 1 from os.files('./Images', false) f where f.HasMetadataDirectory('Exif IFD0')";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);

        Assert.AreEqual(1, table[0].ReadValue(0));
        Assert.AreEqual(1, table[1].ReadValue(0));
    }

    [TestMethod]
    public void WhenHasMetadataTagCalled_ShouldReturnTrue()
    {
        var query = "select 1 from os.files('./Images', false) f where f.HasMetadataTag('Y Resolution')";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);

        Assert.AreEqual(1, table[0].ReadValue(0));
        Assert.AreEqual(1, table[1].ReadValue(0));
    }

    [TestMethod]
    public void WhenAllMetadataJsonCalled_ShouldReturnJson()
    {
        var query = "select f.AllMetadataJson() from os.files('./Images', false) f";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);

        Assert.IsTrue(IsValidJson((string)table[0].ReadValue(0)));
        Assert.IsTrue(IsValidJson((string)table[1].ReadValue(0)));
    }

    [TestMethod]
    public void WhenRetrieveMetadataFromMultipleFiles_ShouldPass()
    {
        var query =
            "select f.Name, m.DirectoryName, m.TagName, m.Description from os.files('./Images', false) f cross apply os.metadata(f.FullPath) m";

        using var vm = CreateAndRunVirtualMachine(query);

        var table = vm.Run();

        Assert.AreEqual(4, table.Columns.Count());

        Assert.AreEqual("Name", table.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual(typeof(string), table.Columns.ElementAt(0).ColumnType);

        Assert.AreEqual("DirectoryName", table.Columns.ElementAt(1).ColumnName);
        Assert.AreEqual(typeof(string), table.Columns.ElementAt(1).ColumnType);

        Assert.AreEqual("TagName", table.Columns.ElementAt(2).ColumnName);
        Assert.AreEqual(typeof(string), table.Columns.ElementAt(2).ColumnType);

        Assert.AreEqual("Description", table.Columns.ElementAt(3).ColumnName);
        Assert.AreEqual(typeof(string), table.Columns.ElementAt(3).ColumnType);

        Assert.IsTrue(table.Count() > 100);
    }

    private static bool IsValidJson(string s)
    {
        try
        {
            JToken.Parse(s);
            return true;
        }
        catch (JsonReaderException e)
        {
            return false;
        }
    }

    private CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(script, Guid.NewGuid().ToString(), new OsSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}
