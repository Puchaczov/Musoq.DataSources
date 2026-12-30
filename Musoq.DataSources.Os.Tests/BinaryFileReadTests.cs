using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Os.Files;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.Os.Tests;

[TestClass]
public sealed class BinaryFileReadTests
{
    private readonly OsLibrary _library = new();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("os-read-");

    [TestCleanup]
    public void Cleanup() => _root.Delete(true);

    private FileEntity Create(byte[] data)
    {
        var path = Path.Combine(_root.FullName, "data.bin");
        File.WriteAllBytes(path, data);
        return new FileEntity(new FileInfo(path), _root.FullName);
    }

    [TestMethod]
    public void ReadRangeHandlesPartialReadsAndTruncation()
    {
        using var complete = new ShortReadStream([1, 2, 3], 3);
        using var truncated = new ShortReadStream([1, 2], 3);
        using var oversized = new ShortReadStream([], long.MaxValue);

        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, OsLibrary.ReadRange(complete, 3, 0, false));
        Assert.IsNull(OsLibrary.ReadRange(truncated, 3, 0, false));
        Assert.IsNull(OsLibrary.ReadRange(oversized, long.MaxValue, 0, false));
    }

    private sealed class ShortReadStream(byte[] data, long reportedLength) : MemoryStream(data)
    {
        public override long Length => reportedLength;
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(1, buffer.Length)]);
    }

    [TestMethod]
    public void RangesKeepWholeFileAndShortReadSemantics()
    {
        byte[] bytes = [0, 1, 2, 255];
        var file = Create(bytes);

        CollectionAssert.AreEqual(bytes, _library.GetFileBytes(file));
        CollectionAssert.AreEqual(bytes, _library.GetFileBytes(file, 8, -9));
        CollectionAssert.AreEqual(bytes, _library.Head(file, int.MaxValue));
        CollectionAssert.AreEqual(bytes, _library.Tail(file, bytes.Length));
        CollectionAssert.AreEqual(bytes[..2], _library.Head(file, 2));
        CollectionAssert.AreEqual(bytes[2..], _library.Tail(file, 2));
        CollectionAssert.AreEqual(bytes[2..], _library.GetFileBytes(file, 2, 2));
        Assert.AreEqual(0, _library.GetFileBytes(file, 0, 20)!.Length);
        Assert.AreEqual(0, _library.Tail(file, 0)!.Length);
        Assert.IsNull(_library.GetFileBytes(file, 3, 2));
        Assert.IsNull(_library.GetFileBytes(file, offset: 1));
        Assert.IsNull(_library.GetFileBytes(file, 1, bytes.Length));
        Assert.IsNull(_library.GetFileBytes(file, 1, long.MaxValue));
        Assert.IsNull(_library.GetFileBytes(file, -1));
        Assert.IsNull(_library.Tail(file, 5));
        Assert.IsNull(_library.Head(file, -1));
        Assert.IsNull(_library.Tail(file, -1));
    }

    [TestMethod]
    public void EmptyAndMissingFilesRemainDistinct()
    {
        var file = Create([]);
        Assert.AreEqual(0, _library.GetFileBytes(file, offset: 1)!.Length);
        Assert.AreEqual(0, _library.Head(file, 1)!.Length);
        Assert.AreEqual(0, _library.Tail(file, 0)!.Length);
        Assert.IsNull(_library.Tail(file, 1));

        File.Delete(file.FullPath);
        Assert.IsNull(_library.GetFileBytes(file, 0));
        Assert.IsNull(_library.Head(file, 0));
        Assert.IsNull(_library.Tail(file, 0));
        Assert.IsNull(_library.GetFileBytes(null!));
        Assert.IsNull(_library.Head(null!, 1));
        Assert.IsNull(_library.Tail(null!, 1));
    }

    [TestMethod]
    public void LargeReadsOwnTheirBytesAndReleaseTheFile()
    {
        var data = new byte[1_048_579];
        new Random(91).NextBytes(data);
        var file = Create(data);
        var first = _library.GetFileBytes(file)!;
        var second = _library.GetFileBytes(file)!;
        CollectionAssert.AreEqual(data, first);
        first[100] ^= 0xFF;
        CollectionAssert.AreEqual(data, second);
        CollectionAssert.AreEqual(data[4095..], _library.GetFileBytes(file, data.Length - 4095, 4095));
        using var exclusive = File.Open(file.FullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.AreEqual(data.Length, exclusive.Length);
    }

    [TestMethod]
    public void CompiledReadsPreserveOffsetsAndNulls()
    {
        var file = Create([0, 1, 2, 255]);
        var path = file.FullPath.Replace('\\', '/').Replace("'", "''");
        var sql = "select ToHex(f.GetFileBytes(2, 2), '|'), ToHex(f.Head(6), '|'), ToHex(f.Tail(2), '|'), " +
                  "case when f.Tail(5) is null then 1 else 0 end as ShortTail, " +
                  "case when f.GetFileBytes(4, 1) is null then 1 else 0 end as ShortRange " +
                  $"from os.file('{path}') f";
        using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new OsSchemaProvider());
        var row = query.Run().Single();
        Assert.AreEqual("02|FF", row.GetValue<string>(0));
        Assert.AreEqual("00|01|02|FF", row.GetValue<string>(1));
        Assert.AreEqual("02|FF", row.GetValue<string>(2));
        Assert.AreEqual(1, row.GetValue<int>(3));
        Assert.AreEqual(1, row.GetValue<int>(4));
    }
}
