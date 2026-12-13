using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class MeasurementTests
{
    [TestMethod]
    public void MissingLostAndOverlappingOperationsCannotPassAsValidMeasurements()
    {
        var span = new SpanRow(
            "test",
            1,
            2,
            2,
            2,
            "Diagnostics-Workload",
            "Operation",
            null,
            null,
            null,
            1,
            10,
            9
        );
        Measurement.RequireComplete([span], 1, 0);
        Assert.ThrowsException<InvalidDataException>(() =>
            Measurement.RequireComplete([span], 2, 0)
        );
        Assert.ThrowsException<InvalidDataException>(() =>
            Measurement.RequireComplete([span], 1, 1)
        );
        Assert.ThrowsException<InvalidDataException>(() =>
            Measurement.RequireComplete([span, span], 2, 0)
        );
        Assert.ThrowsException<InvalidDataException>(() =>
            Measurement.RequireComplete([span with { ProviderName = "Other" }], 1, 0)
        );
    }
}
