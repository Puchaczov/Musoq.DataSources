using System.Diagnostics;
using Musoq.DataSources.SeparatedValues.Benchmark.Measurements;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Performance;

internal static class PartitionScanProbe
{
    public static int Run(int rows, string shape, int depth, int repeats)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(repeats);
        if (shape is not ("repeated" or "wide" or "quoted" or "distinct"))
            throw new ArgumentException("Expected repeated, wide, quoted or distinct.", nameof(shape));

        var benchmark = new SeparatedValuesPartitionBenchmarks
        {
            Rows = rows, Shape = shape, Depth = depth, Observe = true
        };
        benchmark.Setup();
        try
        {
            using var process = Process.GetCurrentProcess();
            Console.WriteLine("shape,rows,depth,mode,iterations,seconds,cpuSeconds,bytes,blocks,emptySeconds");
            _ = benchmark.Scan();
            _ = benchmark.Deliver();
            Measure("scan", benchmark.Scan);
            Measure("typed", benchmark.Deliver);
            return 0;

            void Measure(string mode, Func<long> run)
            {
                long idle = 0;
                long blocks = 0;
                var cpu = process.TotalProcessorTime;
                var allocated = GC.GetTotalAllocatedBytes();
                var start = Stopwatch.GetTimestamp();
                for (var i = 0; i < repeats; i++)
                {
                    _ = run();
                    idle += benchmark.IdleTicks;
                    blocks += benchmark.Blocks;
                }
                var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
                var bytes = GC.GetTotalAllocatedBytes() - allocated;
                var used = (process.TotalProcessorTime - cpu).TotalSeconds;
                var empty = (double)idle / Stopwatch.Frequency;
                Console.WriteLine(FormattableString.Invariant(
                    $"{shape},{rows},{depth},{mode},{repeats},{elapsed:F6},{used:F6},{bytes},{blocks},{empty:F6}"));
            }
        }
        finally
        {
            benchmark.Cleanup();
        }
    }
}
