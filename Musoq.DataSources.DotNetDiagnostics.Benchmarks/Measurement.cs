using Musoq.DataSources.DotNetDiagnostics.Reader;

internal static class Measurement
{
    internal static void RequireComplete(IEnumerable<SpanRow> spans, int iterations, int lost)
    {
        if (lost != 0)
            throw new InvalidDataException("Lost events");
        var operations = spans
            .Where(s => s.ProviderName == "Diagnostics-Workload" && s.OperationName == "Operation")
            .OrderBy(s => s.StartUs)
            .ToArray();
        if (iterations <= 0 || operations.Length != iterations)
            throw new InvalidDataException("Incomplete measurement");
        for (int i = 0; i < operations.Length; i++)
        {
            if (
                operations[i].EndUs < operations[i].StartUs
                || (i > 0 && operations[i].StartUs < operations[i - 1].EndUs)
            )
                throw new InvalidDataException("Invalid measurement interval");
        }
    }
}
