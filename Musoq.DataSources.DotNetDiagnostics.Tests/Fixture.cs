using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

internal sealed class Fixture : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("diagnostics-tests-");

    internal string FilePath(string name) => Path.Combine(root.FullName, name);

    internal string Index(Action<Store> populate, string name = "fixture.midx")
    {
        var path = FilePath(name);
        Store.WriteIndex(path, false, default, populate);
        return path;
    }

    private sealed class ResidualProvider : Musoq.Schema.ISchemaProvider
    {
        public Musoq.Schema.ISchema GetSchema(string schema) =>
            new DotNetSchema { EnablePlanning = false };
    }

    internal static object[][] Query(string sql, bool planning = true)
    {
        using var query = InstanceCreatorHelpers.CompileForExecution(
            sql,
            Guid.NewGuid().ToString(),
            planning ? new DotNetSchemaProvider() : new ResidualProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
        );
        var result = query.Run().ToList();
        return Enumerable.Range(0, result.Count).Select(i => result[i].ReadValues()).ToArray();
    }

    public void Dispose() => root.Delete(true);
}
