using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.RepresentativeTests.Components;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class CompiledScanMeasurements
{
    [TestMethod]
    public void ScanBoundaries()
    {
        var root = Directory.CreateTempSubdirectory("scans-");
        try
        {
            var path = root.FullName.Replace('\\', '/');
            var csv = path + "/rows.csv";
            var json = path + "/rows.json";
            var text = path + "/lines.txt";
            File.WriteAllText(csv, "Id,Flag,Payload\n1,0,a\n2,1,b\n3,1,c\n4,1,d\n");
            File.WriteAllText(json, """
                [{"Id":1,"K":7},{"Id":2,"K":null},{"Id":3},{"Id":4,"K":8}]
                """);
            File.WriteAllText(text, "TODO first\nTODO second\nTODO final\n");
            foreach (var (name, alias, sql, expected) in new[]
            {
                ("csv", "c", $"select c.Id from separatedvalues.comma('{csv}', true, 0) c where c.Flag = 1l skip 1 take 1", "3"),
                ("json", "j", $"select j.K is null as Missing from json.file('{json}') j where j.Id > 1l", "True,True,False"),
                ("computed", "j", $"select j.K is null as Missing from json.file('{json}') j", "False,True,True,False"),
                ("early", "s", $"select s.LineNumber from search.lines('{text}', 'TODO') s take 1", "1"),
                ("order", "s", $"select s.LineNumber from search.lines('{text}', 'TODO') s order by s.LineNumber desc take 1", "3"),
                ("residual", "s", $"select s.LineNumber from search.lines('{text}', 'TODO') s where ToUpper(s.LineText) like '%SECOND%' take 1", "2")
            })
            {
                var trace = new ScanTrace();
                using var observed = InstanceCreatorHelpers.CompileWithoutSettings(sql, trace.Provider);
                var rows = observed.Run().Select(r => r.ReadValue(0)).ToArray();
                Assert.AreEqual(expected, string.Join(",", rows), name);
                Console.WriteLine($"{name} type={rows[0]!.GetType()}");
                var read = trace.Check(alias);
                switch (name)
                {
                    case "csv":
                        Assert.IsTrue(read.Properties.ContainsKey("SeparatedValuesReadPlan"));
                        Assert.IsTrue(read.Properties.ContainsKey("SeparatedValuesSourceContract"));
                        Assert.IsTrue(read.Properties.ContainsKey("SeparatedValuesStructuredLayout"));
                        Assert.IsFalse(read.AcceptedColumns.Any(c => c.Name == "Payload"));
                        Assert.IsNotNull(read.AcceptedPredicate);
                        Assert.AreEqual(1L, read.AcceptedSkip);
                        Assert.AreEqual(1L, read.AcceptedTake);
                        Assert.AreEqual(1, trace.Rows[alias]);
                        break;
                    case "computed":
                        Assert.AreEqual(1, read.AcceptedComputedProjections.Count);
                        break;
                    case "json":
                        Assert.IsNotNull(read.AcceptedPredicate);
                        Assert.IsTrue(read.Properties.ContainsKey("JsonStructuredLayout"));
                        Assert.AreEqual(0, trace.Plans[alias].Request.RequestedComputedProjections.Count);
                        Assert.AreEqual(3, trace.Rows[alias]);
                        break;
                    case "early":
                        Assert.AreEqual(1L, read.AcceptedTake);
                        Assert.AreEqual(1, trace.Rows[alias]);
                        break;
                    default:
                        Assert.IsNull(read.AcceptedTake);
                        Assert.IsTrue(trace.Rows[alias] > 1);
                        break;
                }
                var plan = InstanceCreatorHelpers.InspectPhysicalPlan(sql, new RepresentativeSchemaProvider());
                Assert.AreEqual(name == "order", plan.Contains("PhysicalTopN"), plan);
                Assert.AreEqual(name == "residual", plan.Contains("PhysicalFilter"), plan);
                Assert.AreEqual(name == "residual", plan.Contains("PhysicalTake"), plan);
                if (name == "computed") StringAssert.Contains(plan, "__computed");
                ProviderMeasurement.Profile(sql, new RepresentativeSchemaProvider());
                using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new RepresentativeSchemaProvider());
                CollectionAssert.AreEqual(rows, query.Run().Select(r => r.ReadValue(0)).ToArray());
                long Consume() => alias switch
                {
                    "c" => query.Run().Sum(r => r.GetValue<long?>(0)!.Value),
                    "j" => query.Run().Count(r => r.GetValue<bool>(0)),
                    _ => query.Run().Sum(r => r.GetValue<long>(0))
                };
                ProviderMeasurement.Run("scan-" + name, Consume, alias == "j" ? 2 : long.Parse(expected), 5);
            }
        }
        finally { root.Delete(true); }
    }
}
