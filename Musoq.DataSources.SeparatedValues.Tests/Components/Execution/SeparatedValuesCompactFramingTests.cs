#nullable enable

using System;
using System.Buffers;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.SeparatedValues.Components.Execution;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Execution;

[TestClass]
public class SeparatedValuesCompactFramingTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(5)]
    [DataRow(31)]
    [DataRow(64)]
    public void FramingTracksSplitRowsBlankLinesAndWidthDriftAtEveryLaneOffset(int width)
    {
        var analyzer = new QuoteParitySeparatedValuesRecordBoundaryAnalyzer();
        var record = string.Join('|', Enumerable.Repeat("x", width));
        for (var pad = 0; pad < 64; pad++)
        foreach (var ending in new[] { "\n", "\r\n" })
        foreach (var excess in new[] { false, true })
        {
            var header = new string('|', pad) + ending + ending;
            var row = record + (excess ? "|more" : "") + ending;
            var end = header + record + ending + row;
            var content = end + ending + new string('|', width + 2) + (pad % 2 == 0 ? "é" : "");
            var length = Encoding.UTF8.GetByteCount(content);
            var bytes = ArrayPool<byte>.Shared.Rent(length);
            using var block = new SeparatedValuesByteBlock(0, 0, bytes, length);
            Encoding.UTF8.GetBytes(content, bytes);
            using var result = analyzer.AnalyzeFraming(block, new((byte)'|', width));

            Assert.IsTrue(result.IsCompact);
            Assert.AreEqual(5, result.NewlineCount);
            Assert.AreEqual(pad + ending.Length - 1, result.FirstBoundary);
            Assert.AreEqual(end.Length + ending.Length - 1, result.LastBoundary);
            Assert.AreEqual(2L, result.TailRowCount);
            Assert.AreEqual(header.Length, result.FirstTailRecordOffset);
            Assert.AreEqual(end.Length, result.LastTailRecordEndOffset);
            if (pad % 2 != 0) Assert.IsTrue(result.TailIsAscii);
            Assert.AreEqual(excess ? SeparatedValuesCompactValidationError.ExcessColumns
                : SeparatedValuesCompactValidationError.None, result.ValidationError);
            Assert.AreEqual(excess ? end.Length - 1 : -1, result.ValidationErrorOffset);
            Assert.AreEqual(excess ? 2L : 0L, result.ValidationErrorTailRow);
        }
    }
}
