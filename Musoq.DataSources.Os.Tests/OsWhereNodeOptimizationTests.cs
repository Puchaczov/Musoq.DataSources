using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public class OsWhereNodeOptimizationTests
{
    static OsWhereNodeOptimizationTests()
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
    public void WhenFilesFilteredByExtension_ShouldReturnOnlyMatchingFiles()
    {
        var query = "select f.Name, f.Extension from os.files('./Files', false) f where f.Extension = '.txt'";

        using var vm = CreateAndRunVirtualMachine(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(2, result.Count,
            "Both File1.txt and File2.txt should be returned when filtering by .txt extension");
        Assert.IsTrue(result.All(r => (string)r.ReadValue(1) == ".txt"), "All returned files should have .txt extension");
        Assert.IsTrue(result.Any(r => (string)r.ReadValue(0) == "File1.txt"), "File1.txt should be in results");
        Assert.IsTrue(result.Any(r => (string)r.ReadValue(0) == "File2.txt"), "File2.txt should be in results");
    }

    [TestMethod]
    public void WhenFilesFilteredByName_ShouldReturnOnlyMatchingFile()
    {
        var query = "select f.Name, f.Extension from os.files('./Files', false) f where f.Name = 'File1.txt'";

        using var vm = CreateAndRunVirtualMachine(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Exactly one file named 'File1.txt' should be returned");
        Assert.AreEqual("File1.txt", (string)result[0].ReadValue(0));
        Assert.AreEqual(".txt", (string)result[0].ReadValue(1));
    }

    [TestMethod]
    public void WhenFilesFilteredByNonExistentName_ShouldReturnNoFiles()
    {
        var query = "select f.Name from os.files('./Files', false) f where f.Name = 'NonExistent.txt'";

        using var vm = CreateAndRunVirtualMachine(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "No files should match a non-existent name");
    }

    [TestMethod]
    public void WhenDirectoriesFilteredByName_ShouldReturnOnlyMatchingDirectory()
    {
        var query = "select d.Name from os.directories('./Directories', false) d where d.Name = 'Directory1'";

        using var vm = CreateAndRunVirtualMachine(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Exactly one directory named 'Directory1' should be returned");
        Assert.AreEqual("Directory1", (string)result[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenDirectoriesFilteredByNonExistentName_ShouldReturnNoDirectories()
    {
        var query = "select d.Name from os.directories('./Directories', false) d where d.Name = 'NonExistent'";

        using var vm = CreateAndRunVirtualMachine(query);
        var result = vm.Run().ToList();

        Assert.AreEqual(0, result.Count, "No directories should match a non-existent name");
    }

    private CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(script, Guid.NewGuid().ToString(), new OsSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}
