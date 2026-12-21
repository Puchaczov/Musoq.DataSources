using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.CANBus.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.CANBus.Tests;

[TestClass]
public sealed class FrameMeasurements
{
    [TestMethod]
    public void ReadFrames()
    {
        const int size = 1000;
        var path = Path.GetTempFileName();
        try
        {
            foreach (var stride in new[] { 100, 2, 1 })
            {
                File.WriteAllLines(path, Enumerable.Range(0, size)
                    .Select(i => $"{i},{(i % stride == 0 ? 292 : 293)},8,0x6901000000000000")
                    .Prepend("Timestamp,ID,DLC,Data"));
                foreach (var column in new[] { "ID", "Engine", "single", "twice", "residual", "full" })
                {
                    var schema = new CANBusSchema();
                    var key = new SourcePredicateComparison(SourcePredicateComparisonOperator.Equal,
                        new SourcePredicateColumn(new("ID")), new SourcePredicateLiteral(292u));
                    var signal = new SourcePredicateComparison(SourcePredicateComparisonOperator.Equal,
                        new SourcePredicateColumn(new("Engine.Oil_Temperature")), new SourcePredicateLiteral(90d));
                    var request = SourcePlanRequest.Empty(new("can", "can", "f", "separatedvalues")) with
                    {
                        Predicate = column == "residual" ? new SourcePredicateLogical(SourcePredicateLogicalOperator.And, key, signal) : key,
                        RequiredColumns = column switch
                        {
                            "ID" => [new("ID")],
                            "full" => [new("ID"), new("Timestamp"), new("Data"), new("Engine")],
                            _ => [new("Engine")]
                        }
                    };
                    var plan = schema.TryPlanSource("separatedvalues", request, path, "./Data/1/1.dbc", "dec", "big");
                    Assert.AreSame(key, plan.ExecutionPlan.AcceptedPredicate);
                    Assert.AreEqual(column == "residual", plan.ResidualPredicate is not null);
                    Assert.AreEqual(column != "ID", plan.AcceptedColumns.Count > 0);
                    var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan);
                    var arguments = SourceArguments.Create(path, SourceArguments.Create("./Data/1/1.dbc",
                        SourceArguments.Create("dec", SourceArguments.Create("big", SourceArguments.Empty))));
                    RowSource<MessageFrameEntity> Open() => NativeSourceCalls.Source(schema, arguments)
                        .Read<MessageFrameEntity>("separatedvalues", context);
                    var expectedCount = size / stride;
                    var check = Open().Chunks.SelectMany(c => c).ToArray();
                    Assert.AreEqual(expectedCount, check.Length);
                    for (var i = 0; i < check.Length; i++)
                    {
                        Assert.AreEqual((ulong)(i * stride), check[i].Timestamp);
                        Assert.AreEqual(292u, check[i].ID);
                        Assert.AreEqual("Engine", check[i].Message!.Name);
                        CollectionAssert.AreEqual(Convert.FromHexString("6901000000000000"), check[i].DataAsBytes);
                        Assert.AreEqual(90d, check[i]["Engine"]!["Oil_Temperature"]);
                        Assert.AreEqual(1d, check[i]["Engine"]!["Is_Turned_On"]);
                    }

                    var name = $"frame-{stride:D3}-{column}";
                    Console.WriteLine(name);
                    if (column == "ID")
                        ProviderMeasurement.Run(name + "-first", () => Open().Chunks.First().First().ID, 292);
                    ProviderMeasurement.Run(name, () =>
                    {
                        long sum = 0;
                        foreach (var chunk in Open().Chunks)
                        foreach (var row in chunk)
                        {
                            var value = column switch
                            {
                                "ID" => row.ID,
                                "Engine" => row["Engine"]!.Count,
                                "single" => row["Engine"]!["Oil_Temperature"]!.Value,
                                "twice" => row["Engine"]!["Oil_Temperature"]!.Value + row["Engine"]!["Oil_Temperature"]!.Value,
                                "residual" => row["Engine"]!["Oil_Temperature"] == 90d ? 1 : 0,
                                _ => row.ID + row.DataAsBytes[0] + row["Engine"]!["Oil_Temperature"]!.Value +
                                     row["Engine"]!["Is_Turned_On"]!.Value
                            };
                            sum += (long)value;
                        }
                        return sum;
                    }, expectedCount * (column switch { "ID" => 292, "Engine" => 2, "single" => 90,
                        "twice" => 180, "residual" => 1, _ => 488 }));
                }
            }
        }
        finally { File.Delete(path); }
    }
}
