using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Archives;
using Musoq.DataSources.CANBus;
using Musoq.DataSources.DotNetDiagnostics;
using Musoq.DataSources.FlatFile;
using Musoq.DataSources.System;
using Musoq.DataSources.Os;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
[DoNotParallelize]
public sealed class CompilationIdentityTests
{
    [TestMethod]
    public void IdentityCoversOnlyKnownFixedContracts()
    {
        ICompilationDependencyProvider[] providers = [new SystemSchemaProvider(), new FlatFileSchemaProvider(),
            new ArchivesSchemaProvider(), new DotNetSchemaProvider(), new OsSchemaProvider()];
        Assert.IsTrue(providers.All(provider => provider.CompilationIdentity.HasValue));
        Assert.AreEqual(providers.Length, providers.Select(provider => provider.CompilationIdentity).Distinct().Count());
        Assert.IsNull(new DerivedProvider().CompilationIdentity);
        Assert.IsFalse(new CANBusSchemaProvider() is ICompilationDependencyProvider,
            "DBC columns depend on the input file.");
    }

    [TestMethod]
    public void EquivalentInstancesSkipPlanningAndRevisionChangesRevalidate()
    {
        if (global::System.Diagnostics.Debugger.IsAttached) Assert.Inconclusive("Core disables compilation reuse under a debugger.");
        var scope = Guid.NewGuid().ToString("N");
        var first = new Probe(scope, 1);
        var second = new Probe(scope, 1);
        var revised = new Probe(scope, 2);
        const string sql = "select Value from system.range(4l) where Value >= 2l";
        using var a = InstanceCreatorHelpers.CompileWithoutSettings(sql, first);
        using var b = InstanceCreatorHelpers.CompileWithoutSettings(sql, second);
        using var c = InstanceCreatorHelpers.CompileWithoutSettings(sql, revised);
        Assert.IsTrue(first.Calls > 0);
        Assert.AreEqual(0, second.Calls);
        Assert.IsTrue(revised.Calls > 0);
        CollectionAssert.AreEqual(new long[] { 2, 3 }, b.Run().Select(r => r.GetValue<long>(0)).ToArray());
        Assert.IsTrue(second.Calls > 0, "The cached plan must bind the current provider.");
    }

    private sealed class DerivedProvider : SystemSchemaProvider;

    public sealed class Probe(string scope, int revision) : ICompilationDependencyProvider
    {
        public int Calls;
        public CompilationDependencyIdentity? CompilationIdentity => new(scope, revision);
        public ISchema GetSchema(string schema)
        {
            Interlocked.Increment(ref Calls);
            return new SystemSchema();
        }
    }
}
