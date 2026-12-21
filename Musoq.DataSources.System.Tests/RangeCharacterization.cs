using System;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public sealed class RangeCharacterization
{
    [DataTestMethod]
    [DataRow("select Value from system.range(100000l) where Value >= 50000l", 50000, 50000)]
    [DataRow("select Value from system.range(100000l) order by Value asc take 16", 0, 16)]
    [DataRow("select Value from system.range(100000l) where Value < 0l", 0, 0)]
    public void RepeatedExecutionsPreserveTheSequence(string sql, int first, int count)
    {
        using var query = InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString(),
            new SystemSchemaProvider(), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
        var samples = Environment.GetEnvironmentVariable("MUSOQ_MEASURE_RANGE") == "1" ? 15 : 2;
        for (var pass = 0; pass < samples; pass++)
        {
            var startBytes = GC.GetTotalAllocatedBytes(true);
            var timer = Stopwatch.StartNew();
            var seen = 0;
            long firstTicks = 0;
            foreach (var row in query.Run())
            {
                if (seen == 0) firstTicks = timer.Elapsed.Ticks;
                if (row.GetValue<long>(0) != first + seen) Assert.Fail($"Unexpected value at {seen}");
                seen++;
            }

            var ticks = timer.Elapsed.Ticks;
            var bytes = GC.GetTotalAllocatedBytes(true) - startBytes;
            Assert.AreEqual(count, seen);
            if (samples > 2)
                Console.WriteLine($"range,{count},{pass},{firstTicks},{ticks},{bytes}");
        }
    }
}
