using System;
using System.IO;
using System.Collections.Generic;
using Musoq.Schema.DataSources;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Tests;

[TestClass]
public sealed class CsvJoinMeasurements
{
    [TestMethod]
    public void ProbePayload()
    {
        var probe = Path.GetTempFileName().Replace('\\', '/');
        var build = Path.GetTempFileName().Replace('\\', '/');
        try
        {
            File.WriteAllText(build, "Id,Label\n2,left\n2,right\n");
            var sql = "table Events { Id: int?, Body: string }; table KeysTable { Id: int?, Label: string }; " +
                      "couple separatedvalues.comma with table Events as Logs; couple separatedvalues.comma with table KeysTable as MatchesTable; " +
                      $"select p.Body, b.Label from Logs('{probe}', true, 0) p " +
                      $"inner join MatchesTable('{build}', true, 0) b on p.Id = b.Id";
            foreach (var dense in new[] { false, true })
            {
                var bodies = Enumerable.Range(0, 2048).Select(i => i + new string('x', 512) + "\"end").ToArray();
                var keys = new[] { "1", "2", "2", "3", "" };
                string Key(int i) => dense ? "2" : i < keys.Length ? keys[i] : "3";
                File.WriteAllLines(probe, bodies.Select((s, i) => $"{Key(i)},\"{s.Replace("\"", "\"\"")}\"").Prepend("Id,Body"));
                var expected = bodies.Where((_, i) => Key(i) == "2")
                    .SelectMany(s => new[] { s + "left", s + "right" }).Order().ToArray();
                foreach (var mode in new[] { "disabled", "declined", "normal" })
                {
                    var provider = new JoinSchema(mode, probe);
                    if (mode == "normal" && !dense) ProviderMeasurement.Profile(sql, provider);
                    using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, provider);
                    var values = query.Run().Select(r => r.GetValue<string>(0) + r.GetValue<string>(1)).Order().ToArray();
                    CollectionAssert.AreEqual(expected, values);
                    Console.WriteLine($"probe {mode} column={provider.Column} offered={provider.Offers} accepted={provider.Accepted} pairs={values.Length}");
                    ProviderMeasurement.Run($"join-{mode}-{dense}", () =>
                    {
                        long sum = 0;
                        foreach (var row in query.Run()) sum += row.GetValue<string>(0).Length + row.GetValue<string>(1).Length;
                        return sum;
                    }, expected.Sum(s => s.Length), 3);
                }
            }
        }
        finally
        {
            File.Delete(build);
            File.Delete(probe);
        }
    }

    private sealed class JoinSchema(string mode, string probe) : SeparatedValuesSchema, ISchemaProvider, IQueryScopedRowSourceSchema
    {
        public string Column { get; private set; }

        public int Offers;
        public int Accepted;

        public new RowSource<TRow> GetQueryScopedRowSource<TRow, TMaterializer, TArguments>(
            string name, QueryScopedRowSourceRequest request, TArguments parameters)
            where TMaterializer : struct, IQueryRowMaterializer<TRow>
            where TArguments : struct, ISourceArguments
        {
            var source = base.GetQueryScopedRowSource<TRow, TMaterializer, TArguments>(name, request, parameters);
            return new Observed<TRow>(this, source, mode == "declined");
        }

        private sealed class Observed<T>(JoinSchema owner, RowSource<T> inner, bool decline) :
            RowSource<T>, IInt32ProbeFilterSource
        {
            public override IEnumerable<IReadOnlyList<T>> Chunks => inner.Chunks;
            public bool TryAccept(Int32ProbeFilter filter)
            {
                owner.Offers++;
                if (decline || inner is not IInt32ProbeFilterSource target || !target.TryAccept(filter)) return false;
                owner.Accepted++;
                return true;
            }
        }

        public ISchema GetSchema(string schema) => this;

        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
        {
            var result = base.TryPlanSource(name, request, parameters);
            var events = (string)parameters[0] == probe;
            // Pin the completed two-row side for all modes. The harness owns both files.
            if (events) Column = result.Int32ProbeFilterColumn;
            return result with
            {
                Cardinality = CardinalityEstimate.Exact(events ? 2048 : 2),
                Int32ProbeFilterColumn = !events || mode == "disabled" ? null :
                    mode == "declined" ? "Id" : result.Int32ProbeFilterColumn
            };
        }
    }
}
