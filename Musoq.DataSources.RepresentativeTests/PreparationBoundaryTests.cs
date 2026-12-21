using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.Converter;
using Musoq.DataSources.Os;
using Musoq.DataSources.Search;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Schema;
using Musoq.Schema.Diagnostics;
using Musoq.Runtime;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
[DoNotParallelize]
public sealed class PreparationBoundaryTests
{
    [TestMethod]
    public void ObserveMetadataAndPlanning()
    {
        if (global::System.Diagnostics.Debugger.IsAttached) Assert.Inconclusive("Run outside a debugger.");
        var path = Path.GetTempPath().Replace('\\', '/');
        foreach (var sql in new[]
        {
            "select * from os.runtime()",
            $"select f.Name from os.files('{path}', false) f where f.Extension = '.txt'",
            $"select l.LineText from search.lines('{path}', 'TODO') l"
        })
        {
            var scope = Guid.NewGuid().ToString();
            var seen = false;
            foreach (var version in new[] { 1, 1, 2 })
            {
                var probe = new Instrumented(scope, version);
                using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, probe);
                var search = sql.Contains("search.lines");
                var skip = seen && version == 1 && !search;
                Assert.AreEqual(skip, probe.Lookups == 0);
                if (!search)
                {
                    Assert.AreEqual(skip ? 0 : 1, probe.Metadata);
                    Assert.AreEqual(skip ? 0 : 1, probe.Plans);
                }
                seen = true;
                Console.WriteLine($"{sql} v{version} schema={probe.Lookups}, metadata={probe.Metadata}, plans={probe.Plans}");
            }
        }
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var first = new OsSchemaProvider().CompilationIdentity;
            Assert.IsNotNull(first);
            Assert.AreEqual(first, new OsSchemaProvider().CompilationIdentity);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.AreNotEqual(first, new OsSchemaProvider().CompilationIdentity);
            Assert.IsNull(new Derived().CompilationIdentity);
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.IsNull(new OsSchemaProvider().CompilationIdentity);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    public async Task RepeatedActivationUsesFreshState()
    {
        var root = Directory.CreateTempSubdirectory("bindings-");
        try
        {
            var path = Path.Combine(root.FullName, "data");
            var sql = $"select d.Name from os.directories('{path.Replace('\\', '/')}', false) d";
            var first = new Logger();
            var second = new Logger();
            using var a = InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString(), new OsSchemaProvider(), first);
            using var b = InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString(), new OsSchemaProvider(), second);
            Assert.AreNotSame(a.TypedParameters, b.TypedParameters);
            var missing = new DataSourceWarningCollector();
            Assert.AreEqual(0, b.Run(new TypedQueryRunOptions { DataSourceWarnings = missing }).Count());
            Assert.AreEqual(1, missing.Snapshot().Count);
            Directory.CreateDirectory(Path.Combine(path, "current"));
            var available = new DataSourceWarningCollector();
            var names = await Task.WhenAll(Task.Run(() => a.Run().Single().GetValue<string>(0)),
                Task.Run(() => b.Run(new TypedQueryRunOptions { DataSourceWarnings = available }).Single().GetValue<string>(0)));
            CollectionAssert.AreEqual(new[] { "current", "current" }, names);
            Assert.AreEqual(0, available.Snapshot().Count);
            Assert.AreEqual(1, missing.Snapshot().Count);
            Assert.IsTrue(first.Calls > 0 && second.Calls > 0);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ParametersAreBoundOnEachActivation()
    {
        const string sql = "param(marker: string) select $marker as Tag from os.runtime()";
        using var a = InstanceCreatorHelpers.CompileWithoutSettings(sql, new OsSchemaProvider());
        using var b = InstanceCreatorHelpers.CompileWithoutSettings(sql, new OsSchemaProvider());
        a.TypedParameters.Set("marker", "first");
        b.TypedParameters.Set("marker", "second");
        Assert.AreEqual("second", b.Run().Single().GetValue<string>(0));
        Assert.AreEqual("first", a.Run().Single().GetValue<string>(0));
    }

    private sealed class Derived : OsSchemaProvider;

    private sealed class Logger : ILoggerResolver
    {
        public int Calls;
        public ILogger ResolveLogger() { Calls++; return NullLogger.Instance; }
        public ILogger<T> ResolveLogger<T>() { Calls++; return NullLogger<T>.Instance; }
    }

    public sealed class Instrumented(string scope, int version) : ICompilationDependencyProvider
    {
        public int Lookups, Metadata, Plans;
        public CompilationDependencyIdentity? CompilationIdentity => new(scope, version);
        public ISchema GetSchema(string schema)
        {
            Lookups++;
            return schema == "#search" ? new SearchSchema() : new Observed(this, version);
        }

        private sealed class Observed(Instrumented state, int revision) : OsSchema
        {
            public override SourceDescriptor DescribeSource(string name, SourceDescribeContext context, params object[] parameters)
            {
                state.Metadata++;
                return base.DescribeSource(name, context, parameters);
            }

            public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
            {
                state.Plans++;
                return revision == 1 ? base.TryPlanSource(name, request, parameters) : SourcePlanResult.RejectAll(request);
            }
        }
    }
}
