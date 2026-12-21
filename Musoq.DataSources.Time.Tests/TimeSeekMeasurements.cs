using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Time.Tests;

[TestClass]
public class TimeSeekMeasurements
{
    [TestMethod]
    public void FirstTimestamp()
    {
        var start = DateTimeOffset.UnixEpoch;
        var stop = start.AddDays(10);
        foreach (var skip in new[] { 0, 100000 })
        {
            var request = SourcePlanRequest.Empty(new("time", "time", "t", "interval")) with
            {
                Skip = skip, Take = 10,
                OrderBy = [new(new("DateTime"), OrderDirection.Ascending)]
            };
            var plan = new TimeSchema().TryPlanSource("interval", request, start.ToString("O"), stop.ToString("O"), "seconds");
            Assert.AreEqual(skip, plan.ExecutionPlan.AcceptedSkip);
            Assert.AreEqual(10L, plan.ExecutionPlan.AcceptedTake);
            var context = RuntimeV2TestContexts.CreateExecutionContext(default, executionPlan: plan.ExecutionPlan);
            TimeSource Read() => new(start, stop, "seconds", context);
            CollectionAssert.AreEqual(Enumerable.Range(skip, 10).Select(i => start.AddSeconds(i)).ToArray(),
                Read().Chunks.SelectMany(c => c).Select(t => t.DateTime).ToArray());
            ProviderMeasurement.Run($"time-first-{skip}", () => Read().Chunks.First().First().DateTime.UtcTicks,
                start.AddSeconds(skip).UtcTicks, skip == 0 ? 100 : 10);
        }
    }
}
