using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.SeparatedValues.Components.Parsing;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Parsing;

[TestClass]
public sealed class ReaderBufferPoolTests
{
    [TestMethod]
    public async Task ReuseAcrossWorkersKeepsOverlappingReadersIndependent()
    {
        var pool = new ReaderBufferPool();
        var first = pool.Rent(65536);
        var second = pool.Rent(65536);
        Assert.AreNotSame(first, second);
        pool.Return(first);
        var reused = await Task.Factory.StartNew(() => pool.Rent(65536), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.AreSame(first, reused);
        Assert.AreNotSame(second, reused);
        var larger = pool.Rent(131072);
        Assert.IsTrue(larger.Length >= 131072);
        pool.Return(larger);
        pool.Return(second);
        pool.Return(reused);
    }

    [TestMethod]
    public void FramingOnlySkipsQuoteChecksAfterScanningTheWholeRecord()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "plain,one\r\n\"two\nlines\",quoted\r\n" + new string('a', 8192) + ",tail\n");
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)',', 0, 4096, CancellationToken.None);
            Assert.IsTrue(reader.TryRead(out var plain));
            Assert.IsTrue(plain.KnownUnquoted);
            Assert.IsTrue(reader.TryRead(out var quoted));
            Assert.IsFalse(quoted.KnownUnquoted);
            Assert.IsTrue(reader.TryRead(out var split));
            Assert.IsFalse(split.KnownUnquoted);
            Assert.IsFalse(reader.TryRead(out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Utf8ValidationRejectsInvalidSequencesAndAcceptsSupplementaryScalars()
    {
        SeparatedValuesUtf8Reader.ValidateUtf8("é,東京🌿"u8);
        Assert.ThrowsExactly<InvalidDataException>(() => SeparatedValuesUtf8Reader.ValidateUtf8([0x61, 0x80]));
        Assert.ThrowsExactly<InvalidDataException>(() => SeparatedValuesUtf8Reader.ValidateUtf8([0xf0, 0x9f, 0x8c]));
        Assert.ThrowsExactly<InvalidDataException>(() => SeparatedValuesUtf8Reader.ValidateUtf8([0xc0, 0xaf]));
        Assert.ThrowsExactly<InvalidDataException>(() => SeparatedValuesUtf8Reader.ValidateUtf8([0xed, 0xa0, 0x80]));
    }
}
