using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Musoq.Schema;
using Musoq.Converter;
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
        var withSettings = Environment.GetEnvironmentVariable("MUSOQ_MEASURE_RANGE_SETTINGS") == "1";
        var settings = EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables();
        var logger = new NullLoggerResolver();
        using var query = withSettings
            ? InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString("N"), new SystemSchemaProvider(), settings, logger)
            : InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString("N"), new SystemSchemaProvider(), logger);
        using var process = Process.GetCurrentProcess();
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
            {
                timer.Restart();
                using var repeated = withSettings
                    ? InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString("N"), new SystemSchemaProvider(), settings, logger)
                    : InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString("N"), new SystemSchemaProvider(), logger);
                var compileTicks = timer.Elapsed.Ticks;
                process.Refresh();
                Console.WriteLine($"range,{count},{pass},{firstTicks},{ticks},{bytes},{compileTicks},{process.PeakWorkingSet64}");
            }
        }
    }

    private sealed class NullLoggerResolver : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;
        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }
}
