#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Sources;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;
using Musoq.DataSources.Structured;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using TextRow = Musoq.DataSources.SeparatedValues.Tests.Infrastructure.TestRow1<string>;
using TextMaterializer = Musoq.DataSources.SeparatedValues.Tests.Infrastructure.SeparatedValuesNativeTestSource.TestRow1Materializer<string>;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Execution;

public partial class SeparatedValuesParallelExecutionTests
{
    [TestMethod]
    public void StringPool_DistinguishesDifferentKeysWithTheSameHashAndLength()
    {
        var pool = new StructuredStringPool(1);
        var left = "36bb3d3f3bf2b399"u8;
        var right = "e6ac38471510e6ec"u8;
        Assert.AreEqual(StructuredStringPool.GetPoolHash(left), StructuredStringPool.GetPoolHash(right));

        var first = pool.GetOrAddUtf8(0, left, null, out var firstHint);
        var second = pool.GetOrAddUtf8(0, right, null, out var secondHint);

        Assert.AreNotEqual(firstHint, secondHint);
        Assert.AreEqual("36bb3d3f3bf2b399", first);
        Assert.AreEqual("e6ac38471510e6ec", second);
        Assert.AreSame(first, pool.GetOrAddUtf8(0, left));
        Assert.AreSame(second, pool.GetOrAddUtf8(0, right));
    }

    [TestMethod]
    public void StringPool_ChecksEveryByteAndLengthOfSlicedKeys()
    {
        var pool = new StructuredStringPool(1);
        for (var length = 0; length <= 18; length++)
        {
            var buffer = new byte[length + 2];
            var key = buffer.AsSpan(1, length);
            var expected = new string('a', length);
            key.Fill((byte)'a');
            var original = pool.GetOrAddUtf8(0, key, null, out var hint);
            Assert.AreEqual(expected, original);
            for (var index = 0; index < key.Length; index++)
            {
                key[index] = (byte)'b';
                var other = pool.GetOrAddUtf8(0, key, null, out var otherHint);
                Assert.AreNotEqual(hint, otherHint);
                Assert.AreEqual(Encoding.UTF8.GetString(key), other);
                key[index] = (byte)'a';
            }

            buffer[0] = buffer[^1] = (byte)'z';
            Assert.AreSame(original, pool.GetOrAddUtf8(0, key, null, out var repeated));
            Assert.AreEqual(hint, repeated);
        }
    }

    [TestMethod]
    public void StringPool_GrowthPreservesValuesAndReturnsValidHints()
    {
        var pool = new StructuredStringPool(1);
        var original = pool.GetOrAddUtf8(0, "Å"u8, null, out var initial);
        Assert.AreEqual(0, initial);
        for (var index = 0; index < 9000; index++)
        {
            pool.GetOrAddUtf8(0, Encoding.UTF8.GetBytes($"value-{index}"), null, out var hintId);
            Assert.AreEqual(index + 1, hintId);
        }

        var found = pool.GetOrAddUtf8(0, "Å"u8, "Å", out var hint);
        Assert.AreEqual(initial, hint);
        Assert.AreSame(original, found);
        Assert.AreSame(found, pool.GetOrAddUtf8(0, "Å"u8, null, out var repeated));
        Assert.AreEqual(hint, repeated);
        Assert.IsTrue(pool.RetainedBytes <= StructuredStringPool.MaximumRetainedBytes);
    }

    [TestMethod]
    public void StringPool_SimilarLongValuesRetainExactBytesAcrossGrowth()
    {
        var pool = new StructuredStringPool(1);
        var common = new string('a', 91);
        var first = Encoding.UTF8.GetBytes(common + "é");
        var original = pool.GetOrAddUtf8(0, first);
        for (var index = 0; index < 5000; index++)
            pool.GetOrAddUtf8(0, Encoding.UTF8.GetBytes(common + index));

        var distinct = pool.GetOrAddUtf8(0, Encoding.UTF8.GetBytes(common + "e\u0301"));
        Assert.AreNotEqual(original, distinct);
        Assert.AreSame(original, pool.GetOrAddUtf8(0, first, null, out var slot));
        Assert.IsTrue(slot >= 0);
    }

    [TestMethod]
    public void StringPool_DiscardedEntriesDoNotLeakSlots()
    {
        var pool = new StructuredStringPool(1);
        var text = pool.GetOrAddUtf8(0, "Å"u8, null, out var slot);
        Assert.IsTrue(slot >= 0);
        Assert.AreSame(text, pool.GetOrAddUtf8(0, "Å"u8, "Å", out var repeated));
        Assert.AreEqual(slot, repeated);

        for (var index = 0; index < StructuredStringPool.MaximumValuesPerColumn; index++)
            pool.GetOrAddUtf8(0, Encoding.UTF8.GetBytes($"value-{index}"), null, out slot);

        Assert.IsTrue(pool.IsDisabled);
        Assert.AreEqual(-1, slot);
        Assert.AreEqual("Å", pool.GetOrAddUtf8(0, "Å"u8, null, out slot));
        Assert.AreEqual(-1, slot);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PartitionConsumer_StringHintsAreOptionalAndFollowTheCurrentRow(bool enabled)
    {
        var csv = new StringBuilder("Index,Text\n");
        for (var row = 0; row < 10000; row++)
            csv.Append(row).Append(',').Append(row % 3 == 1 ? "" : "Łódź").Append('\n');

        WithCsv(csv.ToString(), path =>
        {
            var plan = Plan(path, null, [new SourceColumnRef("Text")], null);
            var context = Context(plan, MaximumParallelism("3"));
            var pipeline = new SeparatedValuesScanPipeline(new SeparatedValuesParallelBlockScanPipeline(blockSize: 4096));
            var rows = SeparatedValuesNativeTestSource.Create<string>(path, ",", true, 0, context, pipeline);
            var source = new SeparatedValuesPartitionSource<TextRow, TextMaterializer>(
                (SeparatedValuesQueryRowSource<TextRow, TextMaterializer>)rows, CancellationToken.None);
            var consumer = new TextConsumer(enabled);

            Assert.IsTrue(source.TryConsumePartitions(consumer, 3, CancellationToken.None));
            Assert.AreEqual(10000, consumer.Rows.Count);
            var first = consumer.Rows[0];
            Assert.AreEqual(enabled, first.Slot >= 0);
            for (var i = 0; i < consumer.Rows.Count; i++)
            {
                var item = consumer.Rows[i];
                Assert.AreEqual(i % 3 == 1 ? null : "Łódź", item.Text);
                Assert.AreEqual(i % 3 == 1 ? -1 : first.Slot, item.Slot);
                Assert.AreEqual(enabled, item.Hinted);
            }
        });
    }

    private sealed class TextConsumer(bool enabled) : IOrderedPartitionConsumer<TextRow>
    {
        public List<(string? Text, int Slot, bool Hinted)> Rows { get; } = [];

        public IRowPartition<TextRow> CreatePartition() => new TextPartition(enabled);

        public bool TryCommit(IRowPartition<TextRow> partition)
        {
            Rows.AddRange(((TextPartition)partition).Rows);
            return true;
        }

        public void ConsumeSerial(scoped in TextRow row) => throw new InvalidOperationException("Unexpected replay.");
    }

    private sealed class TextPartition(bool enabled) : IStringKeyPartition<TextRow>
    {
        public bool AcceptsStringKeyHints => enabled;
        public List<(string? Text, int Slot, bool Hinted)> Rows { get; } = [];

        public bool TryAdd(scoped in TextRow row)
        {
            Rows.Add((row.Item0, -1, false));
            return true;
        }

        public bool TryAdd(scoped in TextRow row, int stringKeyHint)
        {
            Rows.Add((row.Item0, stringKeyHint, true));
            return true;
        }
    }
}
