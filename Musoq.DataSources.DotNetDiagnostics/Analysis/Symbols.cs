using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record SourceLocation(
    string TraceId, int StackId, int Depth, string? ModuleName, string? MethodName, int? IlOffset,
    string? FileName, int? LineNumber, string Status
);

public sealed record SourceSite(
    string TraceId, int ProcessId, string Measurement, string? ModuleName, string? MethodName,
    string? FileName, int? LineNumber, string Status, long ExclusiveSamples, double ExclusivePercent
);

internal sealed partial class Store
{
    private sealed record Mapping(
        string TraceId, int? ProcessId, int StackId, int Depth, string? ModuleName, string? MethodName,
        string? Signature, int? Age, int? MethodToken, int? IlOffset, long Weight
    );

    private readonly record struct Line(string? File, int? Number, string Status);

    internal IEnumerable<object> Symbols(AnalysisArguments args, bool hotspots)
    {
        RequireFull("source mapping");
        // Only the two explicit files are opened. Ignore all embedded paths and Source Link.
        using var image = File.OpenRead(args.Text(1));
        using var pe = new PEReader(image);
        using var symbols = File.OpenRead(args.Text(2));
        using var provider = MetadataReaderProvider.FromPortablePdbStream(symbols);
        var pdb = provider.GetMetadataReader();
        var id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
        var matches = pe.ReadDebugDirectory().Where(e => e.Type == DebugDirectoryEntryType.CodeView
            && e.Stamp == id.Stamp && pe.ReadCodeViewDebugDirectoryData(e).Guid == id.Guid).ToArray();
        int age = matches.Length == 1 ? pe.ReadCodeViewDebugDirectoryData(matches[0]).Age : -1;
        var metadata = pe.GetMetadataReader();
        Line Resolve(Mapping map)
        {
            if (matches.Length != 1)
                return new(null, null, matches.Length > 1 ? "Ambiguous" : "SymbolMismatch");
            if (map.Signature == null)
                return new(null, null, "MissingMapping");
            if (map.Signature != id.Guid.ToString("N") || map.Age != age)
                return new(null, null, "ModuleMismatch");
            if (map.MethodToken is not int token || token >> 24 != 6 || map.IlOffset is not >= 0)
                return new(null, null, "MissingOffset");
            int row = token & 0x00ffffff;
            if (row < 1 || row > pdb.MethodDebugInformation.Count || row > metadata.MethodDefinitions.Count)
                return new(null, null, "InvalidToken");
            var method = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row));
            if (method.RelativeVirtualAddress == 0 ||
                map.IlOffset >= pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader().Length)
                return new(null, null, "InvalidOffset");
            var debug = pdb.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(row));
            SequencePoint? point = null;
            foreach (var next in debug.GetSequencePoints())
            {
                if (next.Offset > map.IlOffset)
                    break;
                point = next;
            }
            if (point is not { IsHidden: false } p || p.Document.IsNil)
                return new(null, null, "NoSequencePoint");
            var file = pdb.GetString(pdb.GetDocument(p.Document).Name).Replace((char)92, '/');
            return new(Path.GetFileName(file), p.StartLine, "Resolved");
        }

        bool hasMap = HasEvidence("sourceMapV1");
        var join = hasMap ? "left join sourceMapV1 m on m.StackId=f.StackId and m.Depth=f.Depth" : "";
        var fields = hasMap ? "m.Signature,m.Age,m.MethodToken,m.IlOffset" : "null,null,null,null";
        if (!hotspots)
        {
            foreach (var m in Query<Mapping>($"""
                select f.TraceId,null,f.StackId,f.Depth,f.ModuleName,f.MethodName,{fields},1
                from stackFrames f {join}
                """))
            {
                var line = Resolve(m);
                yield return new SourceLocation(m.TraceId, m.StackId, m.Depth, m.ModuleName, m.MethodName,
                    m.IlOffset, line.File, line.Number, line.Status);
            }
            yield break;
        }
        var w = args.Scope(3);
        foreach (var table in SampleTables())
        {
            var totals = new Dictionary<(string, int), long>();
            var sites = new Dictionary<(string, int, string?, string?, Line), long>();
            foreach (var m in Query<Mapping>($"""
                with samples as (
                    select TraceId,ProcessId,StackId,count(*) n from [{table}]
                    where {w.Points} group by TraceId,ProcessId,StackId
                )
                select s.TraceId,s.ProcessId,s.StackId,0,f.ModuleName,f.MethodName,{fields},s.n
                from samples s left join stackFrames f
                on s.TraceId=f.TraceId and s.StackId=f.StackId and f.Depth=0 {join}
                """, w.Bind))
            {
                int pid = m.ProcessId!.Value;
                var group = (m.TraceId, pid);
                totals[group] = totals.GetValueOrDefault(group) + m.Weight;
                var key = (m.TraceId, pid, m.ModuleName, m.MethodName, Resolve(m));
                sites[key] = sites.GetValueOrDefault(key) + m.Weight;
            }
            foreach (var ((trace, pid, module, method, line), count) in sites)
                yield return new SourceSite(trace, pid, table, module, method, line.File, line.Number,
                    line.Status, count, 100d * count / totals[(trace, pid)]);
        }
    }
}
