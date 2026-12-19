using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Text.Json;
using Musoq.DataSources.Search.Components.Text;

namespace Musoq.DataSources.Search.Benchmarks.Measurements;

internal static class SimdMeasurement
{
    internal static int Run()
    {
        var data = new byte[65536];
        Array.Fill(data, (byte)'x');
        for (var i = 63; i < data.Length; i += 64)
            data[i] = 10;
        foreach (var width in new[] { 0, 16, 32, 64 })
        {
            if (width == 64 && !Vector512.IsHardwareAccelerated ||
                width == 32 && !Vector256.IsHardwareAccelerated ||
                width == 16 && !Vector128.IsHardwareAccelerated)
                continue;
            for (var trial = -2; trial < 7; trial++)
            {
                var timer = Stopwatch.StartNew();
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < 1024; i++)
                {
                    if (AsciiBlock.Inspect(data, 78, true, width) != new AsciiBlock(true, false, 1024))
                        throw new InvalidDataException();
                }
                var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                timer.Stop();
                if (trial >= 0)
                    Console.WriteLine(JsonSerializer.Serialize(new { scenario = $"simd-{width * 8}", trial, bytes,
                        ms = timer.Elapsed.TotalMilliseconds }));
            }
        }
        return 0;
    }
}
