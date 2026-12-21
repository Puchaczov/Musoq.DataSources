using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

public sealed partial class ConcreteDatasourceConformanceTests
{
    private static void AssertInventory(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var missing = expected.Except(actual, StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var added = actual.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var failures = missing.Select(s => $"{s} expected registered overload, observed missing")
            .Concat(added.Select(s => $"{s} expected classified overload, observed unclassified"))
            .ToArray();
        if (failures.Length != 0) Assert.Fail(string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void CapabilityDrift_NamesBothSidesOfAnOverloadChange()
    {
        const string expected = "system.range(System.Int64)";
        const string observed = "system.range(System.String)";
        var failure = Assert.ThrowsExactly<AssertFailedException>(() => AssertInventory([expected], [observed]));
        StringAssert.Contains(failure.Message, expected + " expected registered overload, observed missing");
        StringAssert.Contains(failure.Message, observed + " expected classified overload, observed unclassified");
    }

    [TestMethod]
    public void CapabilityMatrix_MatchesReleaseCatalogAndOverloads()
    {
        var root = FindRepositoryRoot();
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "scripts/release/packages.json")));
        var packages = catalog.RootElement.GetProperty("packages").EnumerateArray()
            .ToDictionary(p => p.GetProperty("packageId").GetString()!, p => p.GetProperty("slug").GetString()!);
        var schemas = CreateSchemas();
        AssertInventory(packages.Keys, schemas.Values.Select(s => s.GetType().Assembly.GetName().Name!));
        var cases = ConcreteCases.Select(c => (c.SchemaName, c.MethodName, c.ParameterTypes))
            .Concat(DynamicCases.Select(c => (c.SchemaName, c.MethodName, c.ParameterTypes)));
        var lines = new List<string>
        {
            "# Provider capabilities by registered overload", "",
            "See [Provider contracts](ProviderContracts.md) for conditions, evidence and regeneration.", "",
            "| Package | Schema and method | Projection | Computed | Predicate | Natural order | Unique | Paging | Rows | Replay | Share | Identity | Evidence |",
            "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |"
        };
        foreach (var (schema, method, types) in cases)
        {
            var slug = packages[schemas[schema].GetType().Assembly.GetName().Name!];
            var signature = $"{schema}.{method}({string.Join(", ", types.Select(Display))})";
            var identity = schema switch
            {
                "system" or "flatfile" or "archives" or "dotnet" or "os" => "C stock",
                "search" or "json" or "separatedvalues" or "can" => "N",
                _ => "?"
            };
            var cells = Capabilities(schema, method);
            lines.Add($"| {slug} | `{signature}` | {cells.Operations} | {identity} | {cells.Evidence} |");
        }

        var path = Path.Combine(root, "scripts/qualification/ProviderCapabilities.md");
        if (Environment.GetEnvironmentVariable("MUSOQ_WRITE_CAPABILITIES") == "1")
            File.WriteAllLines(path, lines);
        Assert.IsTrue(File.Exists(path), "Generate ProviderCapabilities.md from the constructor inventory.");
        var actual = File.ReadAllLines(path);
        AssertInventory(lines, actual);
        CollectionAssert.AreEqual(lines, actual, "Regenerate the capability matrix after editing the inventory.");

        static string Display(Type type) => type.IsGenericType
            ? type.Name.Split('`')[0] + "<" + string.Join(", ", type.GetGenericArguments().Select(Display)) + ">"
            : type.Name;
    }

    private static (string Operations, string Evidence) Capabilities(string schema, string method) =>
        (schema, method) switch
        {
            ("system", "range") => ("N | N | C integral | S Value ↑ | S | C clean | C bounds | C fixed | C fixed", "Range"),
            ("system", "dual") => ("N | N | N | N | N | N | N | S | S", "Range"),
            ("can", "separatedvalues") => ("C dynamic | N | C frame | N | N | N | N | ? | N", "CAN"),
            ("can", _) => ("N | N | C metadata | N | N | N | N | ? | N", "CAN"),
            ("time", _) => ("N | N | C instant | S DateTime ↑ | S | C clean | C fixed | C fixed | C fixed", "Time"),
            ("flatfile", _) => ("N | N | C line | S LineNumber ↑ | S | C clean | N | ? | N", "Flat"),
            ("dotnet", "retentionPath") => ("C fields | N | C fields | C RuntimeId, Depth ↑ | N | N | N | ? | N", "Path"),
            ("dotnet", _) => ("C fields | N | C fields | N | N | C clean | N | ? | N", "Index"),
            ("search", "audit") => ("C fields | N | C text | N | N | C clean | N | ? | N", "Search"),
            ("search", _) => ("C fields | N | C fields | N | N | C clean | N | ? | N", "Search"),
            ("separatedvalues", _) => ("C layout | C layout | C typed + int probe | N | N | C clean | C page | ? | N", "CSV"),
            ("json", _) => ("C layout | C layout | C typed | N | N | C clean | C page | ? | N", "JSON"),
            ("archives", _) => ("N | N | C entry | N | N | N | N | ? | N", "Patterns"),
            ("roslyn", _) => ("N | N | C project | N | N | N | N | ? | N", "Patterns"),
            ("os", "file" or "files" or "directories" or "dlls") => ("N | N | C names | N | N | N | N | ? | N", "Patterns"),
            ("os", _) => ("N | N | C text | N | N | N | N | ? | N", "Patterns"),
            ("git", "repository" or "blame") => ("C fields | N | C text | N | N | N | N | ? | N", "Patterns"),
            ("git", "filehistory") => ("C fields | N | C text | N | N | C clean | N | ? | N", "Patterns"),
            ("git", "branches" or "status" or "remotes") => ("C fields | N | C fields | N | N | N | N | ? | N", "Patterns"),
            ("git", _) => ("C fields | N | C fields | N | N | C clean | N | ? | N", "Patterns"),
            ("docker", _) => ("N | N | C fields | N | N | ? | N | ? | N", "Remote"),
            ("github", "issues" or "pullrequests" or "commits" or "repositories") or ("jira", "issues") =>
                ("N | N | C fields | N | N | ? | N | ? | N", "Remote"),
            ("github" or "jira", _) => ("N | N | C text | N | N | ? | N | ? | N", "Remote"),
            ("openai" or "ollama", _) => ("N | N | N | N | N | N | N | ? | N", "Volatile"),
            _ => ("? | ? | ? | ? | ? | ? | N | ? | N", "Inventory")
        };

    [TestMethod]
    public void CapabilityPlans_KeepLiveOrUnpinnedSourcesIndependent()
    {
        var schemas = CreateSchemas();
        foreach (var item in ConcreteCases.Where(item => item.SchemaName is not ("system" or "time")))
            Check(item.SchemaName, item.MethodName, item.Arguments.ToArray());
        Check("time", "interval", ["08:00", "09:00", "seconds"]);
        Check("openai", "gpt", []);
        Check("ollama", "llm", ["model"]);
        var file = Path.GetTempFileName();
        try
        {
            DiscoveryMeasurements.WriteRows(file, false, 1);
            Check("json", "file", [file]);
            DiscoveryMeasurements.WriteRows(file, true, 1);
            Check("separatedvalues", "comma", [file, true, 0]);
        }
        finally { File.Delete(file); }

        void Check(string schema, string method, object?[] args)
        {
            var identity = new SourceIdentity(schema, method, "a", "a");
            var result = schemas[schema].TryPlanSource(method, SourcePlanRequest.Empty(identity), args);
            Assert.IsNull(result.EnumerationReuseKey, $"{schema}.{method}");
            Assert.AreEqual(result.Replayability, result.ExecutionPlan.Replayability, $"{schema}.{method}");
        }
    }

    [TestMethod]
    public void CapabilityPlans_RespectKeysAndResidualWork()
    {
        var schemas = CreateSchemas();
        SourcePlanRequest Request(string schema, string method) =>
            SourcePlanRequest.Empty(new SourceIdentity(schema, "s", "s", method));
        var request = Request("system", "range");
        var predicate = new SourcePredicateComparison(SourcePredicateComparisonOperator.GreaterOrEqual,
            new SourcePredicateColumn(new SourceColumnRef("Value")), new SourcePredicateLiteral(2L));
        var range = schemas["system"].TryPlanSource("range", request with { Predicate = predicate, Take = 2 }, 6L);
        Assert.IsTrue(range.GuaranteedOrderIsUnique, "system.range(Int64) expected a unique Value order.");
        Assert.AreSame(predicate, range.ExecutionPlan.AcceptedPredicate);
        Assert.IsNull(range.EnumerationReuseKey);
        Assert.AreEqual(2L, range.ExecutionPlan.AcceptedTake);
        var dual = schemas["system"].TryPlanSource("dual", Request("system", "dual") with { Predicate = predicate, Take = 1 });
        Assert.AreSame(predicate, dual.ResidualPredicate);
        Assert.IsNull(dual.ExecutionPlan.AcceptedTake);

        var path = Request("dotnet", "retentionPath");
        foreach (var both in new[] { true, false })
        {
            var result = schemas["dotnet"].TryPlanSource("retentionPath", path with
            {
                RequiredColumns = both ? [new("RuntimeId"), new("Depth")] : [new("Depth")]
            }, "capture.midx", 1L);
            CollectionAssert.AreEqual(both ? new[] { "RuntimeId", "Depth" } : [],
                result.GuaranteedOrder.Select(o => o.Column.Name).ToArray(),
                "dotnet.retentionPath order requires both projected keys.");
            Assert.IsFalse(result.GuaranteedOrderIsUnique);
        }

        var search = Request("search", "lines") with { Take = 1 };
        Assert.AreEqual(1L, schemas["search"].TryPlanSource("lines", search, ".", "TODO").ExecutionPlan.AcceptedTake);
        var ordered = schemas["search"].TryPlanSource("lines", search with
        {
            OrderBy = [new(new("LineNumber"), OrderDirection.Descending)]
        }, ".", "TODO");
        Assert.IsNull(ordered.ExecutionPlan.AcceptedTake, "search.lines(String,String) expected residual TAKE for descending order.");
        Assert.AreEqual(1L, ordered.ResidualTake);

        using var query = InstanceCreatorHelpers.CompileWithoutSettings(
            "select Value from system.range(6l) where Value >= 2 order by Value take 2", new System.SystemSchemaProvider());
        CollectionAssert.AreEqual(new long[] { 2, 3 }, query.Run().Select(r => r.GetValue<long>(0)).ToArray());
    }
}
