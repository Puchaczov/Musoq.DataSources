using System;
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public class OsRuntimeDiscoveryTests
{
    static OsRuntimeDiscoveryTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [DataTestMethod]
    [DataRow("cultures")]
    [DataRow("currentculture")]
    [DataRow("encodings")]
    [DataRow("timezones")]
    [DataRow("runtime")]
    [DataRow("drives")]
    [DataRow("specialfolders")]
    [DataRow("fileattributes")]
    [DataRow("environmentvariables")]
    public void DescNoParameterRuntimeDiscoverySource_ShouldReturnNoParameterSignature(string methodName)
    {
        using var tableStreamQuery = CreateAndRunVirtualMachine($"desc os.{methodName}");
        var tableStream = tableStreamQuery.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(1, tableStream.Columns.Count());
        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(methodName, (string)table[0].ReadValue(0));
    }

    [TestMethod]
    public void DescPathInfo_ShouldReturnPathParameterSignature()
    {
        using var tableStreamQuery = CreateAndRunVirtualMachine("desc os.pathinfo");
        var tableStream = tableStreamQuery.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(2, tableStream.Columns.Count());
        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("pathinfo", (string)table[0].ReadValue(0));
        Assert.AreEqual("path: System.String", (string)table[0].ReadValue(1));
    }

    [TestMethod]
    public void Cultures_ShouldExposeCurrentRuntimeCulturesAndFormattingColumns()
    {
        using var tableStreamQuery = CreateAndRunVirtualMachine("select Name, DecimalSeparator, ShortDatePattern from os.cultures()");
        var tableStream = tableStreamQuery.Run();
        var table = tableStream.ToList();

        Assert.IsTrue(table.Count > 0);
        Assert.IsTrue(table.Any(row => (string)row.ReadValue(0) == CultureInfo.CurrentCulture.Name));
        Assert.IsTrue(tableStream.Columns.Any(column => column.ColumnName == "DecimalSeparator"));
        Assert.IsTrue(tableStream.Columns.Any(column => column.ColumnName == "ShortDatePattern"));
    }

    [TestMethod]
    public void CurrentCulture_ShouldReturnSingleRow()
    {
        using var tableQuery = CreateAndRunVirtualMachine("select CurrentCulture, CurrentUICulture, DecimalSeparator from os.currentculture()");
        var table = tableQuery.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(CultureInfo.CurrentCulture.Name, (string)table[0].ReadValue(0));
        Assert.AreEqual(CultureInfo.CurrentUICulture.Name, (string)table[0].ReadValue(1));
        Assert.IsFalse(string.IsNullOrEmpty((string)table[0].ReadValue(2)));
    }

    [TestMethod]
    public void Encodings_ShouldExposeUtf8AndCodePageEncodings()
    {
        using var tableQuery = CreateAndRunVirtualMachine("select WebName, CodePage from os.encodings()");
        var table = tableQuery.Run().ToList();

        Assert.IsTrue(table.Any(row => string.Equals((string)row.ReadValue(0), "utf-8", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(table.Any(row => (int)row.ReadValue(1) == 1250), "Code page provider should expose windows-1250.");
    }

    [TestMethod]
    public void TimeZones_ShouldReturnSystemTimeZones()
    {
        using var tableStreamQuery = CreateAndRunVirtualMachine("select Id, BaseUtcOffset from os.timezones()");
        var tableStream = tableStreamQuery.Run();
        var table = tableStream.ToList();

        Assert.IsTrue(table.Count > 0);
        Assert.AreEqual("Id", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual("BaseUtcOffset", tableStream.Columns.ElementAt(1).ColumnName);
    }

    [TestMethod]
    public void Runtime_ShouldReturnSingleSafeRowWithoutIdentityColumns()
    {
        using var tableStreamQuery = CreateAndRunVirtualMachine("select * from os.runtime()");
        var tableStream = tableStreamQuery.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(1, table.Count);
        Assert.IsFalse(tableStream.Columns.Any(column => column.ColumnName == "UserName"));
        Assert.IsFalse(tableStream.Columns.Any(column => column.ColumnName == "MachineName"));
        Assert.IsFalse(tableStream.Columns.Any(column => column.ColumnName == "CommandLine"));
        Assert.IsFalse(string.IsNullOrEmpty((string)table[0].ReadValue(0)));
    }

    [TestMethod]
    public void Drives_ShouldReturnAtLeastOneDriveWithoutAssumingDriveLetters()
    {
        using var tableStreamQuery = CreateAndRunVirtualMachine("select Name, IsReady from os.drives()");
        var tableStream = tableStreamQuery.Run();
        var table = tableStream.ToList();

        Assert.IsTrue(table.Count > 0);
        Assert.AreEqual("Name", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual("IsReady", tableStream.Columns.ElementAt(1).ColumnName);
    }

    [TestMethod]
    public void SpecialFolders_ShouldExposeKnownFolderNames()
    {
        using var tableQuery = CreateAndRunVirtualMachine("select s.Name, s.Path, s.Exists from os.specialfolders() s");
        var table = tableQuery.Run();

        Assert.IsTrue(table.Any(row => (string)row.ReadValue(0) == nameof(Environment.SpecialFolder.Desktop)));
    }

    [TestMethod]
    public void FileAttributes_ShouldExposeCommonFileAttributeValues()
    {
        using var tableQuery = CreateAndRunVirtualMachine("select Name, Value from os.fileattributes()");
        var table = tableQuery.Run();
        var names = table.Select(row => (string)row.ReadValue(0)).ToArray();

        CollectionAssert.Contains(names, "Directory");
        CollectionAssert.Contains(names, "Hidden");
        CollectionAssert.Contains(names, "ReadOnly");
    }

    [TestMethod]
    public void EnvironmentVariables_ShouldExposeNamesAndTargetsOnly()
    {
        using var tableQuery = CreateAndRunVirtualMachine("select * from os.environmentvariables()");
        var table = tableQuery.Run();

        Assert.IsTrue(table.Columns.Any(column => column.ColumnName == "Name"));
        Assert.IsTrue(table.Columns.Any(column => column.ColumnName == "Target"));
        Assert.IsFalse(table.Columns.Any(column => column.ColumnName.Contains("Value", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void PathInfo_ShouldReturnSingleRowForExistingAndMissingPaths()
    {
        using var existingQuery = CreateAndRunVirtualMachine("select p.Exists, p.IsDirectory, p.FileName from os.pathinfo('./Files') p");
        var existing = existingQuery.Run().ToList();
        using var missingQuery = CreateAndRunVirtualMachine("select p.Exists, p.IsFile, p.IsDirectory from os.pathinfo('./MissingPathForRuntimeDiscoveryTests') p");
        var missing = missingQuery.Run().ToList();

        Assert.AreEqual(1, existing.Count);
        Assert.AreEqual(true, existing[0].ReadValue(0));
        Assert.AreEqual(true, existing[0].ReadValue(1));

        Assert.AreEqual(1, missing.Count);
        Assert.AreEqual(false, missing[0].ReadValue(0));
        Assert.AreEqual(false, missing[0].ReadValue(1));
        Assert.AreEqual(false, missing[0].ReadValue(2));
    }

    private static CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            script,
            Guid.NewGuid().ToString(),
            new OsSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}
