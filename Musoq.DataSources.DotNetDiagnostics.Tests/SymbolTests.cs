using System.Reflection.PortableExecutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

public sealed partial class AnalysisTests
{
#line 456 "Synthetic.cs"
    public static int KnownMethod(int x) => x + 2;
#line default

    [TestMethod]
    public void PortableSymbolsRequireMatchingImageAndTrace()
    {
        var image = typeof(AnalysisTests).Assembly.Location;
        var symbols = Path.ChangeExtension(image, ".pdb");
        using var stream = File.OpenRead(image);
        using var pe = new PEReader(stream);
        var entry = pe.ReadDebugDirectory().Single(e => e.Type == DebugDirectoryEntryType.CodeView);
        var info = pe.ReadCodeViewDebugDirectoryData(entry);
        var token = typeof(AnalysisTests).GetMethod(nameof(KnownMethod))!.MetadataToken;
        using var files = new Fixture();
        var path = files.Index(db =>
        {
            db.Add("threadSamples", new SampleRow("t", 1, 1, 1, 0, null, null));
            db.Add("stackFrames", new FrameRow("t", 0, 0, 1, "M", "F", "0"));
            db.Evidence("sourceMapV1", new SourceEvidence(0, 0, info.Guid.ToString("N"), info.Age, token, 0));
        });
        var args = $"r'{path}',r'{image}',r'{symbols}'";
        CollectionAssert.AreEqual(new object[] { "Synthetic.cs", 456 },
            Fixture.Query($"select FileName, LineNumber from dotnet.sourceLocations({args})").Single());
        Assert.AreEqual(100d, Fixture.Query($"select ExclusivePercent from dotnet.sourceHotspots({args})").Single()[0]);
        var other = typeof(DotNetSchema).Assembly.Location;
        Assert.AreEqual("SymbolMismatch", Fixture.Query(
            $"select Status from dotnet.sourceLocations(r'{path}',r'{other}',r'{symbols}')").Single()[0]);
    }
}
