using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public class ZipTests
{
    static ZipTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestInitialize]
    public void Initialize()
    {
        if (!Directory.Exists("./Results"))
            Directory.CreateDirectory("./Results");
    }

    [TestMethod]
    public void SimpleZipSelectTest()
    {
        var query = @"select FullName from disk.zip('./Files.zip')";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(1, tableStream.Columns.Count());
        Assert.AreEqual("FullName", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual(typeof(string), tableStream.Columns.ElementAt(0).ColumnType);

        Assert.IsTrue(table.Count == 3, "Table should have 3 entries");

        Assert.IsTrue(table.Any(row =>
            (string)row.ReadValues()[0] == "Files/File1.txt"
        ), "First entry should be Files/File1.txt");

        Assert.IsTrue(table.Any(row =>
            (string)row.ReadValues()[0] == "Files/File2.txt"
        ), "Second entry should be Files/File2.txt");

        Assert.IsTrue(table.Any(row =>
            (string)row.ReadValues()[0] == "Files/SubFolder/File3.txt"
        ), "Third entry should be Files/SubFolder/File3.txt");
    }

    private CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(script, Guid.NewGuid().ToString(), new OsSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}