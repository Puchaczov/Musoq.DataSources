#nullable enable

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Os.Compare.Directories;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
[DoNotParallelize]
public sealed class OsNativeEnumTests
{
    [TestMethod]
    public void Directories_AttributesUsesDirectoryInfoCarrierAndPortableNames()
    {
        var (tableColumns, table) = Run(
            "select Name, FullName, Attributes, EnumName(Attributes) as AttributeName " +
            "from os.directories('./Directories', false) order by FullName");

        PortableEnumAssertions.AssertEnumColumn(
            tableColumns,
            "Attributes",
            typeof(int),
            typeof(int),
            typeof(FileAttributes),
            EnumUnderlyingKind.Int32,
            isFlags: true,
            ["Directory", "Hidden", "ReadOnly"]);
        PortableEnumAssertions.AssertNoClrEnumValues(table);

        var expectedDirectories = Directory.GetDirectories("./Directories")
            .Select(path => new DirectoryInfo(path))
            .OrderBy(info => info.FullName, StringComparer.Ordinal)
            .ToArray();
        Assert.AreEqual(expectedDirectories.Length, table.Count);

        for (var index = 0; index < expectedDirectories.Length; index++)
        {
            var expected = expectedDirectories[index];
            var row = table[index];
            Assert.AreEqual(expected.Name, row.ReadValue(0));
            Assert.AreEqual(expected.FullName, row.ReadValue(1));
            Assert.AreEqual((int)expected.Attributes, row.ReadValue(2));
            Assert.AreEqual(Enum.GetName(typeof(FileAttributes), expected.Attributes), row.ReadValue(3));
        }
    }

    [TestMethod]
    public void Directories_AttributesSupportsFlagsPredicatesWithoutEnumMaterialization()
    {
        var (tableColumns, table) = Run(
            "select Name, Attributes, " +
            "HasAnyFlags(Attributes, 'Directory') as HasDirectory, " +
            "HasAllFlags(Attributes, 'Directory') as AllDirectory " +
            "from os.directories('./Directories', false) order by Name");

        PortableEnumAssertions.AssertEnumColumn(
            tableColumns,
            "Attributes",
            typeof(int),
            typeof(int),
            typeof(FileAttributes),
            EnumUnderlyingKind.Int32,
            isFlags: true);
        Assert.IsTrue(table.All(row => (bool)row.ReadValue(2)));
        Assert.IsTrue(table.All(row => (bool)row.ReadValue(3)));
        Assert.IsFalse(table.SelectMany(static row => row.ReadValues()).Any(static value => value is Enum));
    }

    [TestMethod]
    public void Directories_AttributesReorderedAndAliasedProjectionRetainsDescriptor()
    {
        var (tableColumns, table) = Run(
            "select d.Attributes as Flags, d.Name as DirectoryName " +
            "from os.directories('./Directories', false) d order by DirectoryName");

        PortableEnumAssertions.AssertEnumColumn(
            tableColumns,
            "Flags",
            typeof(int),
            typeof(int),
            typeof(FileAttributes),
            EnumUnderlyingKind.Int32,
            isFlags: true,
            ["Directory"]);
        Assert.IsNull(tableColumns.Single(column => column.ColumnName == "DirectoryName").EnumType);
        PortableEnumAssertions.AssertNoClrEnumValues(table);
    }

    [TestMethod]
    public void DirectoriesCompare_StateUsesPrimitiveValuesAndDeclaredNames()
    {
        var (tableColumns, table) = Run(
            "select State, EnumName(State), SourceFileRelative, DestinationFileRelative " +
            "from os.dirscompare('./Directories/Directory1', './Directories/Directory2')");

        PortableEnumAssertions.AssertEnumColumn(
            tableColumns,
            "State",
            typeof(int),
            typeof(int),
            typeof(State),
            EnumUnderlyingKind.Int32,
            isFlags: false,
            ["TheSame", "Modified", "Added", "Removed"]);
        PortableEnumAssertions.AssertNoClrEnumValues(table);
        Assert.IsFalse(tableColumns.Any(column =>
            column.ColumnName is "SourceFile" or "DestinationFile" or "SourceRoot" or "DestinationRoot"));

        Assert.IsTrue(table.Any(row => (int)row.ReadValue(0) == (int)State.Removed &&
                                       (string)row.ReadValue(1) == nameof(State.Removed) &&
                                       ((string?)row.ReadValue(2))?.EndsWith("TextFile1.txt", StringComparison.Ordinal) == true &&
                                       row.ReadValue(3) is null));
        Assert.IsTrue(table.Count(row => (int)row.ReadValue(0) == (int)State.Added) >= 2);
        Assert.IsTrue(table.Where(row => (int)row.ReadValue(0) == (int)State.Added)
            .All(row => (string)row.ReadValue(1) == nameof(State.Added) && row.ReadValue(2) is null && row.ReadValue(3) is string));
    }

    [TestMethod]
    public void DirectoriesCompare_TheSameStateAndSparseProjectionRemainPortable()
    {
        var (tableColumns, table) = Run(
            "select c.State as ComparisonState, c.DestinationFileRelative " +
            "from os.dirscompare('./Directories/Directory1', './Directories/Directory1') c");

        PortableEnumAssertions.AssertEnumColumn(
            tableColumns,
            "ComparisonState",
            typeof(int),
            typeof(int),
            typeof(State),
            EnumUnderlyingKind.Int32,
            isFlags: false,
            ["TheSame"]);
        PortableEnumAssertions.AssertNoClrEnumValues(table);
        Assert.IsTrue(table.Count > 0);
        Assert.IsTrue(table.All(row => (int)row.ReadValue(0) == (int)State.TheSame));
    }

    [TestMethod]
    public void Directories_AttributesResidualEqualityAndFlagsKeepPrimitiveCarrier()
    {
        var expected = Directory.GetDirectories("./Directories")
            .Select(path => new DirectoryInfo(path))
            .Where(info => info.Attributes == FileAttributes.Directory)
            .Select(info => info.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var (equalityColumns, equality) = Run(
            "select Name, Attributes from os.directories('./Directories', false) d " +
            "where d.Attributes = 'Directory' order by d.Name");
        var (flagsColumns, flags) = Run(
            "select Name, Attributes from os.directories('./Directories', false) d " +
            "where HasAnyFlags(d.Attributes, 'Directory') and HasAllFlags(d.Attributes, 'Directory') " +
            "order by d.Name");

        PortableEnumAssertions.AssertEnumColumn(
            equalityColumns,
            "Attributes",
            typeof(int),
            typeof(int),
            typeof(FileAttributes),
            EnumUnderlyingKind.Int32,
            isFlags: true);
        PortableEnumAssertions.AssertEnumColumn(
            flagsColumns,
            "Attributes",
            typeof(int),
            typeof(int),
            typeof(FileAttributes),
            EnumUnderlyingKind.Int32,
            isFlags: true);
        PortableEnumAssertions.AssertNoClrEnumValues(equality);
        PortableEnumAssertions.AssertNoClrEnumValues(flags);

        CollectionAssert.AreEqual(expected, equality.Select(row => (string)row.ReadValue(0)).ToArray());
        Assert.IsTrue(flags.All(row => ((int)row.ReadValue(1) & (int)FileAttributes.Directory) != 0));
    }

    [TestMethod]
    public void DirectoriesCompare_StateResidualMembershipNullChecksAndNamesRemainPortable()
    {
        const string source = "os.dirscompare('./Directories/Directory1', './Directories/Directory2')";
        var (addedColumns, added) = Run($"select State, EnumName(State) from {source} c where c.State = 'Added'");
        var (notAddedColumns, notAdded) = Run($"select State from {source} c where c.State <> 'Added'");
        var (membershipColumns, membership) = Run($"select State from {source} c where c.State in ('Added', 'Removed')");
        var (notMembershipColumns, notMembership) = Run($"select State from {source} c where c.State not in ('Added')");
        var (isNullColumns, isNull) = Run($"select State from {source} c where c.State is null");
        var (isNotNullColumns, isNotNull) = Run($"select State from {source} c where c.State is not null");

        foreach (var (tableColumns, table) in new[] { (addedColumns, added), (notAddedColumns, notAdded), (membershipColumns, membership), (notMembershipColumns, notMembership), (isNullColumns, isNull), (isNotNullColumns, isNotNull) })
        {
            PortableEnumAssertions.AssertEnumColumn(
                tableColumns,
                "State",
                typeof(int),
                typeof(int),
                typeof(State),
                EnumUnderlyingKind.Int32,
                isFlags: false);
            PortableEnumAssertions.AssertNoClrEnumValues(table);
        }

        Assert.AreEqual(2, added.Count);
        Assert.IsTrue(added.All(row => (int)row.ReadValue(0) == (int)State.Added && (string)row.ReadValue(1) == nameof(State.Added)));
        Assert.AreEqual(1, notAdded.Count);
        Assert.AreEqual((int)State.Removed, notAdded[0].ReadValue(0));
        Assert.AreEqual(3, membership.Count);
        Assert.AreEqual(1, notMembership.Count);
        Assert.AreEqual((int)State.Removed, notMembership[0].ReadValue(0));
        Assert.AreEqual(0, isNull.Count);
        Assert.AreEqual(3, isNotNull.Count);
    }

    private static (System.Collections.Generic.IReadOnlyList<Musoq.Schema.ISchemaColumn>, System.Collections.Generic.List<Musoq.Schema.IReadOnlyRow>) Run(string query)
    {
        using var compiled = InstanceCreatorHelpers.CompileForExecution(
            query,
            $"OsNativeEnum_{Guid.NewGuid():N}",
            new OsSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
        var stream = compiled.Run();
        return (stream.Columns, stream.ToList());
    }
}
