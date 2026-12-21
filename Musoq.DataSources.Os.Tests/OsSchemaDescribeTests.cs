using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Os.Compare.Directories;
using Musoq.DataSources.Os.Dlls;
using Musoq.DataSources.Os.Files;
using Musoq.DataSources.Os.Metadata;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public class OsSchemaDescribeTests
{
    static OsSchemaDescribeTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void DescSchema_ShouldListAllAvailableMethods()
    {
        var query = "desc os";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(4, tableStream.Columns.Count(), "Should have 4 columns: Name and up to 3 parameters");
        Assert.AreEqual("Name", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual("Param 0", tableStream.Columns.ElementAt(1).ColumnName);
        Assert.AreEqual("Param 1", tableStream.Columns.ElementAt(2).ColumnName);
        Assert.AreEqual("Param 2", tableStream.Columns.ElementAt(3).ColumnName);

        Assert.AreEqual(20, table.Count, "Should have 20 rows (17 single-overload methods + 3 metadata overloads)");

        var methodNames = table.Select(row => (string)row.ReadValue(0)).ToList();

        Assert.AreEqual(1, methodNames.Count(m => m == "file"), "Should contain 'file' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "files"), "Should contain 'files' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "directories"), "Should contain 'directories' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "zip"), "Should contain 'zip' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "processes"), "Should contain 'processes' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "dlls"), "Should contain 'dlls' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "dirscompare"), "Should contain 'dirscompare' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "cultures"), "Should contain 'cultures' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "currentculture"), "Should contain 'currentculture' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "encodings"), "Should contain 'encodings' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "timezones"), "Should contain 'timezones' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "runtime"), "Should contain 'runtime' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "drives"), "Should contain 'drives' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "specialfolders"), "Should contain 'specialfolders' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "fileattributes"), "Should contain 'fileattributes' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "environmentvariables"), "Should contain 'environmentvariables' method once");
        Assert.AreEqual(1, methodNames.Count(m => m == "pathinfo"), "Should contain 'pathinfo' method once");
        Assert.AreEqual(3, methodNames.Count(m => m == "metadata"),
            "Should contain 'metadata' method 3 times (3 overloads)");

        var fileRow = table.First(row => (string)row.ReadValue(0) == "file");
        Assert.AreEqual("path: System.String", (string)fileRow.ReadValue(1));
        Assert.IsNull(fileRow.ReadValue(2), "Second parameter should be null for file method");
        Assert.IsNull(fileRow.ReadValue(3), "Third parameter should be null for file method");

        var filesRow = table.First(row => (string)row.ReadValue(0) == "files");
        Assert.AreEqual("directory: System.String", (string)filesRow.ReadValue(1));
        Assert.AreEqual("useSubdirectories: System.Boolean", (string)filesRow.ReadValue(2));
        Assert.IsNull(filesRow.ReadValue(3), "Third parameter should be null for files method");

        var processesRow = table.First(row => (string)row.ReadValue(0) == "processes");
        Assert.AreEqual("processes", (string)processesRow.ReadValue(0));
        Assert.IsNull(processesRow.ReadValue(1), "processes() should have no parameters");
        Assert.IsNull(processesRow.ReadValue(2));
        Assert.IsNull(processesRow.ReadValue(3));

        var dirsCompareRow = table.First(row => (string)row.ReadValue(0) == "dirscompare");
        Assert.AreEqual("sourceDirectory: System.String", (string)dirsCompareRow.ReadValue(1));
        Assert.AreEqual("destinationDirectory: System.String", (string)dirsCompareRow.ReadValue(2));
        Assert.IsNull(dirsCompareRow.ReadValue(3));

        var culturesRow = table.First(row => (string)row.ReadValue(0) == "cultures");
        Assert.IsNull(culturesRow.ReadValue(1));
        Assert.IsNull(culturesRow.ReadValue(2));
        Assert.IsNull(culturesRow.ReadValue(3));

        var pathInfoRow = table.First(row => (string)row.ReadValue(0) == "pathinfo");
        Assert.AreEqual("path: System.String", (string)pathInfoRow.ReadValue(1));
        Assert.IsNull(pathInfoRow.ReadValue(2));
        Assert.IsNull(pathInfoRow.ReadValue(3));
    }

    [TestMethod]
    public void DescFiles_ShouldReturnMethodSignature()
    {
        var query = "desc os.files";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count(), "Should have 3 columns");
        Assert.AreEqual("Name", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual("Param 0", tableStream.Columns.ElementAt(1).ColumnName);
        Assert.AreEqual("Param 1", tableStream.Columns.ElementAt(2).ColumnName);

        Assert.AreEqual(1, table.Count, "Should have exactly 1 row");

        var row = table.First();
        Assert.AreEqual("files", (string)row.ReadValue(0));
        Assert.AreEqual("directory: System.String", (string)row.ReadValue(1));
        Assert.AreEqual("useSubdirectories: System.Boolean", (string)row.ReadValue(2));
    }

    [TestMethod]
    public void DescFile_ShouldReturnMethodSignature()
    {
        var query = "desc os.file";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(2, tableStream.Columns.Count(), "Should have 2 columns");
        Assert.AreEqual("Name", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual("Param 0", tableStream.Columns.ElementAt(1).ColumnName);

        Assert.AreEqual(1, table.Count, "Should have exactly 1 row");

        var row = table.First();
        Assert.AreEqual("file", (string)row.ReadValue(0));
        Assert.AreEqual("path: System.String", (string)row.ReadValue(1));
    }

    [TestMethod]
    public void DescDirectories_ShouldReturnMethodSignature()
    {
        var query = "desc os.directories";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.AreEqual(1, table.Count);

        var row = table.First();
        Assert.AreEqual("directories", (string)row.ReadValue(0));
        Assert.AreEqual("directory: System.String", (string)row.ReadValue(1));
        Assert.AreEqual("useSubdirectories: System.Boolean", (string)row.ReadValue(2),
            "Parameter name should match actual constructor parameter");
    }

    [TestMethod]
    public void DescZip_ShouldReturnMethodSignature()
    {
        var query = "desc os.zip";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(2, tableStream.Columns.Count(), "Should have 2 columns (Name, Param 0)");
        Assert.AreEqual(1, table.Count);

        var row = table.First();
        Assert.AreEqual("zip", (string)row.ReadValue(0));
        Assert.AreEqual("path: System.String", (string)row.ReadValue(1),
            "Parameter name should match actual constructor parameter");
    }

    [TestMethod]
    public void DescProcesses_ShouldReturnMethodSignatureWithNoParameters()
    {
        var query = "desc os.processes";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(1, tableStream.Columns.Count(), "Should have only 1 column (Name)");
        Assert.AreEqual(1, table.Count);

        var row = table.First();
        Assert.AreEqual("processes", (string)row.ReadValue(0));
    }

    [TestMethod]
    public void DescDlls_ShouldReturnMethodSignature()
    {
        var query = "desc os.dlls";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.AreEqual(1, table.Count);

        var row = table.First();
        Assert.AreEqual("dlls", (string)row.ReadValue(0));
        Assert.AreEqual("path: System.String", (string)row.ReadValue(1));
        Assert.AreEqual("useSubdirectories: System.Boolean", (string)row.ReadValue(2));
    }

    [TestMethod]
    public void DescDirsCompare_ShouldReturnMethodSignature()
    {
        var query = "desc os.dirscompare";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.AreEqual(1, table.Count);

        var row = table.First();
        Assert.AreEqual("dirscompare", (string)row.ReadValue(0));
        Assert.AreEqual("sourceDirectory: System.String", (string)row.ReadValue(1),
            "First parameter name should match actual constructor parameter");
        Assert.AreEqual("destinationDirectory: System.String", (string)row.ReadValue(2),
            "Second parameter name should match actual constructor parameter");
    }

    [TestMethod]
    public void DescMetadata_ShouldReturnAllOverloads()
    {
        var query = "desc os.metadata";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(4, tableStream.Columns.Count(), "Should have 4 columns (Name, Param 0, Param 1, Param 2)");
        Assert.AreEqual(3, table.Count, "Should have 3 rows for 3 overloads");

        var methodNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        Assert.IsTrue(methodNames.All(name => name == "metadata"), "All rows should be for metadata method");

        var overload1 = table.ElementAt(0);
        Assert.AreEqual("metadata", (string)overload1.ReadValue(0));
        Assert.AreEqual("directoryOrFile: System.String", (string)overload1.ReadValue(1));
        Assert.IsNull(overload1.ReadValue(2));
        Assert.IsNull(overload1.ReadValue(3));

        var overload2 = table.ElementAt(1);
        Assert.AreEqual("metadata", (string)overload2.ReadValue(0));
        Assert.AreEqual("pathDirectoryOrFile: System.String", (string)overload2.ReadValue(1));
        Assert.AreEqual("throwOnMetadataReadError: System.Boolean", (string)overload2.ReadValue(2));
        Assert.IsNull(overload2.ReadValue(3));

        var overload3 = table.ElementAt(2);
        Assert.AreEqual("metadata", (string)overload3.ReadValue(0));
        Assert.AreEqual("directory: System.String", (string)overload3.ReadValue(1));
        Assert.AreEqual("useSubDirectories: System.Boolean", (string)overload3.ReadValue(2));
        Assert.AreEqual("throwOnMetadataReadError: System.Boolean", (string)overload3.ReadValue(3));
    }

    [TestMethod]
    public void DescUnknownMethod_ShouldThrowException()
    {
        var query = "desc os.unknownmethod";

        try
        {
            using var vm = CreateAndRunVirtualMachine(query);
            var table = vm.Run();
            Assert.Fail("Should have thrown an exception for unknown method");
        }
        catch (Exception ex)
        {
            var message = ex.InnerException?.Message ?? ex.Message;
            Assert.IsTrue(
                message.Contains("unknownmethod", StringComparison.OrdinalIgnoreCase),
                $"Error message should mention the unknown method. Got: {message}");
            Assert.IsTrue(
                message.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("Available data sources", StringComparison.OrdinalIgnoreCase),
                $"Error message should be helpful. Got: {message}");
        }
    }

    [TestMethod]
    public void DescSchema_ShouldHaveConsistentColumnTypes()
    {
        var query = "desc os";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run();

        foreach (var column in table.Columns)
            Assert.AreEqual(typeof(string), column.ColumnType,
                $"Column '{column.ColumnName}' should be of type string");
    }

    [TestMethod]
    public void DescFiles_ShouldHaveConsistentColumnTypes()
    {
        var query = "desc os.files";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run();

        foreach (var column in table.Columns)
            Assert.AreEqual(typeof(string), column.ColumnType,
                $"Column '{column.ColumnName}' should be of type string");
    }

    [TestMethod]
    public void DescMetadata_ShouldShowParameterTypesCorrectly()
    {
        var query = "desc os.metadata";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run();

        var allParams = table.SelectMany(row => new[] { row.ReadValue(1), row.ReadValue(2), row.ReadValue(3) })
            .Where(p => p != null)
            .Select(p => (string)p)
            .ToList();

        Assert.IsTrue(allParams.Any(p => p.Contains("System.String")), "Should have System.String parameters");
        Assert.IsTrue(allParams.Any(p => p.Contains("System.Boolean")), "Should have System.Boolean parameters");
    }

    [TestMethod]
    public void DescDirsCompare_ShouldShowTwoStringParameters()
    {
        var query = "desc os.dirscompare";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run();

        var row = table.First();

        var param1 = (string)row.ReadValue(1);
        var param2 = (string)row.ReadValue(2);

        Assert.IsTrue(param1.Contains("sourceDirectory") && param1.Contains("System.String"),
            $"First parameter should be sourceDirectory: System.String, got: {param1}");
        Assert.IsTrue(param2.Contains("destinationDirectory") && param2.Contains("System.String"),
            $"Second parameter should be destinationDirectory: System.String, got: {param2}");
    }

    [TestMethod]
    public void DescSchema_ShouldIncludeAllDataSourceTypes()
    {
        var query = "desc os";

        using var vm = CreateAndRunVirtualMachine(query);
        var table = vm.Run();

        var methodNames = table.Select(row => (string)row.ReadValue(0)).Distinct().ToList();

        Assert.AreEqual(18, methodNames.Count, "Should have 18 distinct method names");
        Assert.IsTrue(methodNames.Contains("file"));
        Assert.IsTrue(methodNames.Contains("files"));
        Assert.IsTrue(methodNames.Contains("directories"));
        Assert.IsTrue(methodNames.Contains("zip"));
        Assert.IsTrue(methodNames.Contains("processes"));
        Assert.IsTrue(methodNames.Contains("dlls"));
        Assert.IsTrue(methodNames.Contains("dirscompare"));
        Assert.IsTrue(methodNames.Contains("metadata"));
        Assert.IsTrue(methodNames.Contains("cultures"));
        Assert.IsTrue(methodNames.Contains("currentculture"));
        Assert.IsTrue(methodNames.Contains("encodings"));
        Assert.IsTrue(methodNames.Contains("timezones"));
        Assert.IsTrue(methodNames.Contains("runtime"));
        Assert.IsTrue(methodNames.Contains("drives"));
        Assert.IsTrue(methodNames.Contains("specialfolders"));
        Assert.IsTrue(methodNames.Contains("fileattributes"));
        Assert.IsTrue(methodNames.Contains("environmentvariables"));
        Assert.IsTrue(methodNames.Contains("pathinfo"));
    }

    [TestMethod]
    public void DescFilesWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.files('./Files', false)";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());

        Assert.IsTrue(table.Count > 0, "Should have rows describing the table columns");

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(FileEntity.Name),
            nameof(FileEntity.FileName),
            nameof(FileEntity.CreationTime),
            nameof(FileEntity.CreationTimeUtc),
            nameof(FileEntity.LastAccessTime),
            nameof(FileEntity.LastAccessTimeUtc),
            nameof(FileEntity.LastWriteTime),
            nameof(FileEntity.LastWriteTimeUtc),
            nameof(FileEntity.Extension),
            nameof(FileEntity.FullPath),
            nameof(FileEntity.DirectoryName),
            nameof(FileEntity.DirectoryPath),
            nameof(FileEntity.Exists),
            nameof(FileEntity.IsReadOnly),
            nameof(FileEntity.Length)
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescFileWithArgs_ShouldReturnSameTableSchemaAsFiles()
    {
        var fileQuery = "desc os.file('./Files/File1.txt')";
        var filesQuery = "desc os.files('./Files', false)";

        using var fileTableStreamQuery = CreateAndRunVirtualMachine(fileQuery);
        var fileTableStream = fileTableStreamQuery.Run();
        var fileTable = fileTableStream.ToList();
        using var filesTableStreamQuery = CreateAndRunVirtualMachine(filesQuery);
        var filesTableStream = filesTableStreamQuery.Run();
        var filesTable = filesTableStream.ToList();

        Assert.AreEqual(filesTable.Count, fileTable.Count);
        Assert.AreEqual(filesTableStream.Columns.Count(), fileTableStream.Columns.Count());

        for (var i = 0; i < filesTable.Count; i++)
        {
            Assert.AreEqual(filesTable[i].ReadValue(0), fileTable[i].ReadValue(0));
            Assert.AreEqual(filesTable[i].ReadValue(1), fileTable[i].ReadValue(1));
            Assert.AreEqual(filesTable[i].ReadValue(2), fileTable[i].ReadValue(2));
        }
    }

    [TestMethod]
    public void DescDirectoriesWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.directories('./Directories', false)";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.IsTrue(table.Count > 0);

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(DirectoryInfo.FullName),
            nameof(DirectoryInfo.Attributes),
            nameof(DirectoryInfo.CreationTime),
            nameof(DirectoryInfo.CreationTimeUtc),
            nameof(DirectoryInfo.LastAccessTime),
            nameof(DirectoryInfo.LastAccessTimeUtc),
            nameof(DirectoryInfo.LastWriteTime),
            nameof(DirectoryInfo.LastWriteTimeUtc),
            nameof(DirectoryInfo.Exists),
            nameof(DirectoryInfo.Extension),
            nameof(DirectoryInfo.Name),
            nameof(DirectoryInfo.Parent),
            nameof(DirectoryInfo.Root),
            "DirectoryInfo"
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescProcessesWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.processes()";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.IsTrue(table.Count > 0);

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(System.Diagnostics.Process.BasePriority),
            nameof(System.Diagnostics.Process.EnableRaisingEvents),
            nameof(System.Diagnostics.Process.ExitCode),
            nameof(System.Diagnostics.Process.ExitTime),
            nameof(System.Diagnostics.Process.Handle),
            nameof(System.Diagnostics.Process.HandleCount),
            nameof(System.Diagnostics.Process.HasExited),
            nameof(System.Diagnostics.Process.Id),
            nameof(System.Diagnostics.Process.MachineName),
            nameof(System.Diagnostics.Process.MainWindowTitle),
            "PagedMemorySize64",
            nameof(System.Diagnostics.Process.ProcessName),
            nameof(System.Diagnostics.Process.ProcessorAffinity),
            nameof(System.Diagnostics.Process.Responding),
            nameof(System.Diagnostics.Process.StartTime),
            nameof(System.Diagnostics.Process.TotalProcessorTime),
            nameof(System.Diagnostics.Process.UserProcessorTime),
            "Directory",
            "FileName"
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescDirsCompareWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.dirscompare('./Directories', './Directories')";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.IsTrue(table.Count > 0);

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(CompareDirectoriesResult.SourceFile),
            nameof(CompareDirectoriesResult.DestinationFile),
            nameof(CompareDirectoriesResult.State),
            nameof(CompareDirectoriesResult.SourceRoot),
            nameof(CompareDirectoriesResult.DestinationRoot),
            nameof(CompareDirectoriesResult.SourceFileRelative),
            nameof(CompareDirectoriesResult.DestinationFileRelative)
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescMetadataWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.metadata('./Images')";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.IsTrue(table.Count > 0);

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(MetadataEntity.FullName),
            nameof(MetadataEntity.DirectoryName),
            nameof(MetadataEntity.TagName),
            nameof(MetadataEntity.Description)
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescZipWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.zip('./TestZip.zip')";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.IsTrue(table.Count > 0);

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(ZipArchiveEntry.Name),
            nameof(ZipArchiveEntry.FullName),
            nameof(ZipArchiveEntry.CompressedLength),
            nameof(ZipArchiveEntry.LastWriteTime),
            nameof(ZipArchiveEntry.Length),
            "IsDirectory",
            "Level"
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescDllsWithArgs_ShouldReturnTableSchema()
    {
        var query = "desc os.dlls('./TestDll.dll')";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(3, tableStream.Columns.Count());
        Assert.IsTrue(table.Count > 0);

        var columnNames = table.Select(row => (string)row.ReadValue(0)).ToList();
        var expectedColumns = new[]
        {
            nameof(DllInfo.FileInfo),
            nameof(DllInfo.Assembly),
            nameof(DllInfo.Version)
        };

        foreach (var expectedColumn in expectedColumns)
            Assert.IsTrue(columnNames.Contains(expectedColumn),
                $"Should have '{expectedColumn}' column");
    }

    [TestMethod]
    public void DescFilesNoArgs_VsWithArgs_ShouldReturnDifferentResults()
    {
        var queryNoArgs = "desc os.files";
        using var vmNoArgs = CreateAndRunVirtualMachine(queryNoArgs);
        var tableNoArgs = vmNoArgs.Run().ToList();

        var queryWithArgs = "desc os.files('./Files', false)";
        using var vmWithArgs = CreateAndRunVirtualMachine(queryWithArgs);
        var tableWithArgs = vmWithArgs.Run().ToList();

        Assert.AreNotEqual(tableNoArgs.Count, tableWithArgs.Count,
            "Method signature vs table schema should have different row counts");

        Assert.AreEqual(1, tableNoArgs.Count);
        Assert.AreEqual("files", (string)tableNoArgs.First().ReadValue(0));

        Assert.IsTrue(tableWithArgs.Count > 1);
        var columnNames = tableWithArgs.Select(row => (string)row.ReadValue(0)).ToList();
        Assert.IsTrue(columnNames.Contains(nameof(FileEntity.Name)));
        Assert.IsTrue(columnNames.Contains(nameof(FileEntity.FullPath)));
    }

    private CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            script,
            Guid.NewGuid().ToString(),
            new OsSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}
