using System;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Musoq.Converter;
using Musoq.Evaluator;
using Musoq.Schema;

namespace Musoq.DataSources.Tests.Common;

/// <summary>Opt-in local measurements. A normal test run only validates a single execution.</summary>
public static class ProviderMeasurement
{
    public static bool Enabled => Environment.GetEnvironmentVariable("MUSOQ_PROVIDER_SAMPLES") == "1";

    public static void Profile(string sql, ISchemaProvider provider)
    {
        if (!Enabled) return;
        Console.WriteLine(InstanceCreatorHelpers.InspectPhysicalPlan(sql, provider));
        using var compiled = InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString(),
            provider, new SilentLogger(), new CompilationOptions(instrumentationMode: QueryInstrumentationMode.Full));
        var result = compiled.RunWithProfile();
        foreach (var _ in result.Rows) { }
        Console.WriteLine(result.ProfileText);
    }

    private sealed class SilentLogger : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;
        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }

    public static void Run(string name, Func<long> consume, long expected, int operations = 1)
    {
        if (consume() != expected) throw new InvalidOperationException($"Unexpected result for {name}");
        if (!Enabled) return;
        for (var pass = -3; pass < 10; pass++)
        {
            var bytes = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            long checksum = 0;
            for (var i = 0; i < operations; i++) checksum = unchecked(checksum + consume());
            var ticks = Stopwatch.GetElapsedTime(start).Ticks;
            bytes = GC.GetTotalAllocatedBytes(true) - bytes;
            if (checksum != unchecked(expected * operations)) throw new InvalidOperationException(name);
            if (pass >= 0)
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"sample,{name},{pass},{(double)ticks / operations:F3},{(double)bytes / operations:F3},{expected}"));
        }
    }
}
