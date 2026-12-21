using Musoq.Runtime;

namespace Musoq.DataSources.Tests.Common;

/// <summary>Compute the benchmark's row-count-seeded shape checksum without retaining rows.</summary>
public struct ShapeChecksum : IQueryValueConsumer
{
    private long _rows;
    private long _hash;
    private long _factor;
    private int _width;

    public void Visit<T>(int columnIndex, in T value) => _width++;

    public bool EndRow()
    {
        // Defer the seed contribution until the final row count is known.
        _factor = _rows == 0 ? 31 : unchecked(_factor * 31);
        _hash = unchecked(_hash * 31 + _width);
        _width = 0;
        _rows++;
        return true;
    }

    public static long Consume(CompiledQuery query)
    {
        var visitor = new ShapeChecksum();
        query.Consume(ref visitor);
        return unchecked(visitor._rows * visitor._factor + visitor._hash);
    }
}
