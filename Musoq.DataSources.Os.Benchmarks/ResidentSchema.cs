using Musoq.Plugins;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Managers;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Os.Benchmarks;

public sealed record ResidentFrame(byte[] Payload);

public sealed class ResidentSchema : SchemaBase
{
    private readonly Source _source;

    public ResidentSchema(byte[][] frames) : base("resident", CreateLibrary())
    {
        _source = new Source(frames.Select(data => new ResidentFrame(data)).ToArray());
    }

    public override ISchemaTable GetTableByName(string name, SourceMetadataContext context, params object?[] parameters)
        => new FrameTable();

    public override RowSource<T> GetRowSource<T, TArguments>(string name, SourceExecutionContext context,
        TArguments arguments) => EnsureSourceType<T, ResidentFrame>(name, _source);

    private static MethodsAggregator CreateLibrary()
    {
        var manager = new MethodsManager();
        manager.RegisterLibraries(new FrameLibrary());
        return new MethodsAggregator(manager);
    }

    public sealed class FrameLibrary : LibraryBase;

    private sealed class Source(ResidentFrame[] frames) : RowSource<ResidentFrame>
    {
        public override IEnumerable<IReadOnlyList<ResidentFrame>> Chunks { get; } = frames.Chunk(100).ToArray();
    }

    private sealed class FrameTable : ISchemaTable
    {
        public ISchemaColumn[] Columns { get; } = [new SchemaColumn(nameof(ResidentFrame.Payload), 0, typeof(byte[]))];
        public SchemaTableMetadata Metadata { get; } = new(typeof(ResidentFrame));
        public ISchemaColumn? GetColumnByName(string name) => Columns.SingleOrDefault(c => c.ColumnName == name);
        public ISchemaColumn[] GetColumnsByName(string name) => Columns.Where(c => c.ColumnName == name).ToArray();
    }
}
