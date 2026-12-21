using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Json;
using Musoq.DataSources.SeparatedValues;
using Musoq.DataSources.System;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class DiscoveryMeasurements
{
    internal static void WriteRows(string path, bool csv, int count) =>
        File.WriteAllText(path, csv ? "Id\n" + string.Join("\n", Enumerable.Range(0, count)) + "\n"
            : JsonSerializer.Serialize(Enumerable.Range(0, count).Select(Id => new { Id })));

    internal static SourcePlanRequest Request(bool csv) => SourcePlanRequest.Empty(
        new SourceIdentity(csv ? "separatedvalues" : "json", csv ? "comma" : "file", "d", "d")) with
    {
        RequiredColumns = [new("Id")], Skip = 90, Take = 20,
        SourceRuntimeSettings = new Dictionary<string, string> { ["separatedvalues.inference_max_time_ms"] = "5000" }
    };

    [TestMethod]
    public void PlanningAndJoin()
    {
        var path = Path.GetTempFileName();
        try
        {
            foreach (var csv in new[] { true, false })
            {
                WriteRows(path, csv, 100);
                var request = Request(csv);
                ISchema schema = csv ? new SeparatedValuesSchema() : new JsonSchema();
                object[] args = csv ? [path, true, 0] : [path];
                SourcePlanResult Plan() => schema.TryPlanSource(request.Identity.MethodName, request, args);
                var plan = Plan();
                Console.WriteLine($"CSV={csv} page={plan.Cardinality}");
                Assert.AreEqual(90L, plan.ExecutionPlan.AcceptedSkip);
                ProviderMeasurement.Run(csv ? "csv-plan" : "json-plan", () => Plan().ExecutionPlan.AcceptedTake!.Value, 20, 20);
            }

            var source = $"json.file('{path.Replace('\\', '/')}')";
            foreach (var page in new[] { false, true })
            foreach (var facts in new[] { false, true })
            {
                var provider = new Provider(facts);
                var left = page ? $"(select j.Id from {source} j skip 90 take 20)" : source;
                var sql = $"select d.Id, r.Value from {left} d inner join system.range(50000l) r on d.Id = r.Value";
                ProviderMeasurement.Profile(sql, provider);
                using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, provider);
                var expected = Enumerable.Range(page ? 90 : 0, page ? 10 : 100).Select(i => ((long)i, (long)i)).ToArray();
                var actual = query.Run().Select(r => (r.GetValue<long>(0), r.GetValue<long>(1))).Order().ToArray();
                CollectionAssert.AreEqual(expected, actual);
                ProviderMeasurement.Run("join-" + (page ? "page" : "full") + (facts ? "-facts" : "-unknown"),
                    () => query.Run().Sum(r => r.GetValue<long>(0) + r.GetValue<long>(1)),
                    expected.Sum(pair => pair.Item1 * 2), 3);
            }
        }
        finally { File.Delete(path); }
    }

    private sealed class Provider(bool facts) : JsonSchema, ISchemaProvider
    {
        public ISchema GetSchema(string schema) => schema == "#system" ? new SystemSchema() : this;
        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
        {
            var result = base.TryPlanSource(name, request, parameters);
            Console.WriteLine($"JSON skip={result.AcceptedSkip}, take={result.AcceptedTake}, facts={facts}, estimate={result.Cardinality}");
            return facts ? result : result with { Cardinality = CardinalityEstimate.Unknown("Control") };
        }
    }
}
