#nullable enable

using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.Archives.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ArchivesNativeEnumRelationalTests
{
    [TestMethod]
    public void CompressionType_RelationalShapesPreserveCarrierMetadataAndValues()
    {
        var queries = new[]
        {
            "with entries as (select e.Key, e.CompressionType from archives.file('./Files/Example1/archives.zip') e) " +
            "select entries.CompressionType from entries where entries.CompressionType = 'None'",
            "select e.Kind from (select a.CompressionType as Kind from archives.file('./Files/Example1/archives.zip') a) e",
            "select leftEntry.CompressionType from archives.file('./Files/Example1/archives.zip') leftEntry " +
            "inner join archives.file('./Files/Example1/archives.zip') rightEntry " +
            "on leftEntry.CompressionType = rightEntry.CompressionType where leftEntry.Key = 'text1.txt'",
            "select e.CompressionType, Count(e.Key) as Total " +
            "from archives.file('./Files/Example1/archives.zip') e group by e.CompressionType",
            "select distinct e.CompressionType from archives.file('./Files/Example1/archives.zip') e",
            "select e.CompressionType from archives.file('./Files/Example1/archives.zip') e " +
            "union all (CompressionType) select f.CompressionType from archives.file('./Files/Example1/archives.zip') f",
            "select e.CompressionType, RowNumber() over (partition by e.CompressionType order by e.Key) as RowNo " +
            "from archives.file('./Files/Example1/archives.zip') e order by e.Key"
        };

        foreach (var query in queries)
        {
            var (tableColumns, table) = Run(query);
            var enumColumn = tableColumns.SingleOrDefault(column => column.EnumType is not null);
            Assert.IsNotNull(enumColumn, $"No enum metadata for query: {query}");
            Assert.AreEqual(typeof(int), enumColumn!.ColumnType, query);
            Assert.AreEqual(typeof(int), enumColumn.SourceReadType, query);
            Assert.IsTrue(table.Count > 0, query);
            Assert.IsTrue(table.SelectMany(static row => row.ReadValues()).All(static value => value is not Enum), query);
        }
    }

    [TestMethod]
    public void CompressionType_RelationalAliasesDoNotLeakClrEnums()
    {
        var (tableColumns, table) = Run(
            "select e.CompressionType as Kind, e.Key as Entry " +
            "from archives.file('./Files/Example1/archives.zip') e " +
            "order by Entry");

        PortableEnumAssertions.AssertEnumColumn(
            tableColumns,
            "Kind",
            typeof(int),
            typeof(int),
            typeof(SharpCompress.Common.CompressionType),
            Schema.EnumUnderlyingKind.Int32,
            isFlags: false);
        PortableEnumAssertions.AssertNoClrEnumValues(table);
    }

    private static (System.Collections.Generic.IReadOnlyList<Musoq.Schema.ISchemaColumn>, System.Collections.Generic.List<Musoq.Schema.IReadOnlyRow>) Run(string query)
    {
        using var compiled = InstanceCreatorHelpers.CompileForExecution(
            query,
            $"ArchivesNativeEnumRelational_{Guid.NewGuid():N}",
            new ArchivesSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
        var stream = compiled.Run();
        return (stream.Columns, stream.ToList());
    }
}
