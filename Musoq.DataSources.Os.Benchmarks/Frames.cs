using System.Buffers.Binary;

namespace Musoq.DataSources.Os.Benchmarks;

internal enum Reduction
{
    Header,
    Bits,
    Variable,
    Conditional,
    Nested,
    Malformed,
    Selective
}

internal readonly record struct Totals(long Count, long? Sum);

internal static class Frames
{
    internal const int Records = 10_000;

    // A separate truncated corpus lets every timed query enumerate its directory without filtering.
    internal static void Prepare(string root, int files)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(files);
        if (Directory.Exists(root))
            throw new IOException("Choose a fresh benchmark directory.");

        var valid = Directory.CreateDirectory(Path.Combine(root, "good"));
        var damaged = Directory.CreateDirectory(Path.Combine(root, "mixed"));
        var buffer = new byte[Records * 15 / 2];
        for (var file = 0; file < files; file++)
        {
            var offset = 0;
            for (var record = 0; record < Records; record++)
            {
                var seed = file * 47 + record * 13;
                buffer[offset++] = (byte)(32 + (seed & 7));
                buffer[offset++] = (byte)(seed % 239);
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), seed % 8191 - 4095);
                offset += sizeof(int);
                buffer[offset++] = (byte)(seed & 1);
                if ((seed & 1) != 0)
                    buffer[offset++] = (byte)(seed >> 3);
            }

            var name = $"{file:D6}.bin";
            File.WriteAllBytes(Path.Combine(valid.FullName, name), buffer);
            var length = file % 17 == 1 ? offset - 1 : offset;
            File.WriteAllBytes(Path.Combine(damaged.FullName, name), buffer.AsSpan(0, length));
        }
    }

    // Only commit a frame's contribution after every record has passed the bounds checks.
    internal static Totals Read(IEnumerable<byte[]> buffers, Reduction reduction)
    {
        long count = 0;
        long total = 0;
        foreach (var bytes in buffers)
        {
            ReadOnlySpan<byte> data = bytes;
            long rows = 0;
            long sum = 0;
            while (data.Length >= 7 && data.Length >= 7 + data[6])
            {
                var length = data[6];
                var value = reduction switch
                {
                    Reduction.Bits => data[0] & 7,
                    Reduction.Variable => length,
                    Reduction.Selective => data[1],
                    Reduction.Conditional when data[0] != 35 => 0,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(data[2..])
                };
                sum = checked(sum + value);
                rows++;
                data = data[(7 + length)..];
            }

            if (!data.IsEmpty)
            {
                if (reduction != Reduction.Malformed)
                    throw new InvalidDataException("A strict frame is incomplete.");
                continue;
            }

            count += rows;
            total = checked(total + sum);
        }

        return new Totals(count, count == 0 ? null : total);
    }
}
