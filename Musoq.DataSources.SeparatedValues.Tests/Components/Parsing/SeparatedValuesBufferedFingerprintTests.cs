using System;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Structured;

using Musoq.DataSources.SeparatedValues.Components.Parsing;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Parsing;

[TestClass]
public sealed class SeparatedValuesBufferedFingerprintTests
{
    [TestMethod]
    public void PlainRange_StopsBeforeSplitUtf8AndPreservesAbsoluteOffsets()
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-plain-range-{Guid.NewGuid():N}.csv");
        try
        {
            var first = new string('a', 4094) + "\n";
            File.WriteAllText(path, first + "Łódź\nb\nlast", new UTF8Encoding(false));
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)';', 0, 4096, CancellationToken.None);
            reader.Prepare();
            Assert.AreEqual(first, Encoding.UTF8.GetString(reader.ReadPlainRange(out var offset)));
            Assert.AreEqual(0L, offset);
            Assert.IsTrue(reader.TryRead(out var split));
            Assert.AreEqual(4095L, split.StartOffset);
            Assert.AreEqual("Łódź", Encoding.UTF8.GetString(split.Bytes));
            Assert.IsTrue(reader.ReadPlainRange(out offset).SequenceEqual("b\n"u8));
            Assert.AreEqual(split.EndOffset, offset);
            Assert.IsTrue(reader.TryRead(out var last));
            Assert.AreEqual(offset + 2, last.StartOffset);
            Assert.IsTrue(last.Bytes.SequenceEqual("last"u8));
            Assert.IsFalse(reader.TryRead(out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PlainRange_MalformedTailLeavesCursorAtFirstRecord(bool invalidUtf8)
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-plain-invalid-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllBytes(path, invalidUtf8 ? [65, 10, 0xff, 10] : [65, 10, 66, 13, 67, 10]);
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)';');
            reader.Prepare();
            Assert.IsTrue(reader.ReadPlainRange(out _).IsEmpty);
            Assert.AreEqual(0L, reader.NextRecordOffset);
            Assert.IsTrue(reader.TryRead(out var first));
            Assert.IsTrue(first.Bytes.SequenceEqual("A"u8));
            Assert.ThrowsExactly<InvalidDataException>(() => reader.TryRead(out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow("a;Łódź\r\n\nb;台北\nc;9")]
    [DataRow("a;Łódź\n\r\nb;台北\r\nc;9\r\n")]
    [DataRow("a;Łódź\nb;\"two\nlines\"\nc;9\n")]
    public void BufferedRecords_PreserveBytesAndOffsetsAfterPreamble(string input)
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-buffered-rows-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllText(path, "preamble\r\n" + input, new UTF8Encoding(true));
            var identity = StructuredFileIdentity.Capture(path, "test");
            using var expected = new SeparatedValuesUtf8Reader(path, (byte)';', 1, 4096, CancellationToken.None);
            using var actual = new SeparatedValuesUtf8Reader(path, (byte)';', 1, 4096, CancellationToken.None);
            actual.EnsureBufferedFingerprintMatches(identity);
            Assert.AreEqual(!input.Contains('"'), actual.HasPlainBuffer);
            var count = 0;
            while (expected.TryRead(out var reference))
            {
                Assert.IsTrue(actual.TryReadPlain(out var row));
                Assert.AreEqual(reference.StartOffset, row.StartOffset);
                Assert.AreEqual(reference.EndOffset, row.EndOffset);
                Assert.IsTrue(reference.Bytes.SequenceEqual(row.Bytes));
                count++;
            }

            Assert.AreEqual(3, count);
            Assert.IsFalse(actual.TryReadPlain(out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void BufferedRecords_InvalidTailFailsOnlyWhenRead(bool invalidEncoding)
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-buffered-invalid-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllBytes(path, invalidEncoding ? [65, 10, 0xff, 10] : [65, 10, 66, 13, 67, 10]);
            var identity = StructuredFileIdentity.Capture(path, "test");
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)',', 0, 4096, CancellationToken.None);
            reader.EnsureBufferedFingerprintMatches(identity);
            Assert.IsTrue(reader.TryReadPlain(out var first));
            Assert.IsTrue(first.Bytes.SequenceEqual("A"u8));
            Assert.ThrowsExactly<InvalidDataException>(() => reader.TryReadPlain(out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void BufferedValidation_WhenContentChangesWithStableLengthAndTimestamp_RejectsDrift()
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-buffered-fingerprint-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, "Value\n1\n", new UTF8Encoding(false));

        try
        {
            var identity = StructuredFileIdentity.Capture(path, "test");
            File.WriteAllText(path, "Value\n2\n", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, new DateTime(identity.LastWriteTimeUtcTicks, DateTimeKind.Utc));

            using var reader = new SeparatedValuesUtf8Reader(
                path,
                (byte)',',
                0,
                4096,
                CancellationToken.None);

            var exception = Assert.ThrowsExactly<StructuredSchemaDriftException>(() =>
                reader.EnsureBufferedFingerprintMatches(identity));

            StringAssert.Contains(exception.Message, "file identity changed after planning");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
