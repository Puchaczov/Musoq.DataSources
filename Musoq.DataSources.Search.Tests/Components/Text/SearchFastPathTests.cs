#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Musoq.Schema.DataSources;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Execution;
using Musoq.DataSources.Search.Components.Text;
using Musoq.DataSources.Search.Entities;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;

using Musoq.DataSources.Search.Sources;

namespace Musoq.DataSources.Search.Tests.Components.Text;

[TestClass]
public sealed class SearchFastPathTests
{
    private sealed class LineWriter : IChunkWriter<SearchLine>
    {
        public CancellationToken CancellationToken => default;
        public List<SearchLine> Rows { get; } = [];
        public void Write(IReadOnlyList<SearchLine> rows) => Rows.AddRange(rows);
    }

    [TestMethod]
    public void LineSinkKeepsOccurrencesAcrossOverlappingBatches()
    {
        var writer = new LineWriter();
        using var sink = new SearchLineSink("file", true, writer, null, static _ => { },
            new SearchResourceBudget(SearchResourceLimits.Default));
        sink.AcceptMatches([new MatchSpan(0, 1, 1, 0), new MatchSpan(1, 1, 1, 1)]);
        sink.CompleteLine(1, "aa", 0);
        Assert.IsFalse(sink.HasMatchesOnLine(1));
        sink.AcceptMatches([new MatchSpan(3, 1, 2, 0), new MatchSpan(5, 1, 3, 0)]);
        sink.AcceptMatch(new MatchSpan(6, 1, 3, 1));
        Assert.IsTrue(sink.HasMatchesOnLine(2));
        sink.CompleteLine(3, "aa", 5);
        sink.CompleteLine(2, "a", 3);
        sink.CompleteLine(2, "a", 3);
        sink.Flush();
        Assert.AreEqual(3L, sink.MatchingLinesObserved);
        Assert.AreEqual(5L, sink.OccurrencesObserved);
        CollectionAssert.AreEqual(new long[] { 2, 2, 1 }, writer.Rows.Select(row => row.OccurrenceCount).ToArray());
    }

    [TestMethod]
    public void SearchSource_ShouldResetReusableMatcherBetweenFiles()
    {
        var root = CreateTemporaryRoot();

        try
        {
            Write(root, "first.txt", "fixture");
            Write(root, "second.txt", "fixture");

            var rows = new SearchMatchesSource(
                    root,
                    "TODO",
                    RuntimeV2TestContexts.CreateExecutionContext(),
                    filePath => new StringReader(
                        Path.GetFileName(filePath) == "first.txt" ? "TO" : "DO"))
                .Chunks
                .SelectMany(static chunk => chunk)
                .ToArray();

            Assert.AreEqual(0, rows.Length);
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void NoMatchLiteralScan_ShouldHaveFlatAllocationSlopeAsInputGrows()
    {
        var root = CreateTemporaryRoot();
        var path = Path.Combine(root, "input.txt");

        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(path, "fixture");

            var small = MeasureNoMatchAllocation(path, BuildNoMatchContent(128));
            var large = MeasureNoMatchAllocation(path, BuildNoMatchContent(8_192));

            Assert.IsTrue(
                large - small <= 32 * 1024,
                $"No-match allocation grew by {large - small:N0} bytes for input growth.");
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void OptionalLineText_ShouldChangeMaterializationWithoutChangingOccurrenceSet()
    {
        var root = CreateTemporaryRoot();
        const string content = "TODO TODO\nordinary\nTODO\n";

        try
        {
            Write(root, "input.txt", "fixture");

            var matches = new SearchMatchesSource(
                    root,
                    "TODO",
                    RuntimeV2TestContexts.CreateExecutionContext(),
                    _ => new StringReader(content))
                .Chunks
                .SelectMany(static chunk => chunk)
                .ToArray();
            var lines = new SearchLinesSource(
                    root,
                    "TODO",
                    RuntimeV2TestContexts.CreateExecutionContext(),
                    _ => new StringReader(content))
                .Chunks
                .SelectMany(static chunk => chunk)
                .ToArray();

            Assert.AreEqual(3, matches.Length);
            Assert.AreEqual(
                matches.Length,
                lines.Sum(static row => checked((int)row.OccurrenceCount)));
            Assert.IsTrue(matches.All(static row => row.MatchText == "TODO"));
            Assert.IsTrue(lines.All(static row => row.LineText is not null));
            Assert.IsTrue(lines.All(static row => row.Origin is null && row.PatternId is null));
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void LiteralScan_ShouldCarryPartialLineAndCountSkippedBlocks()
    {
        var root = CreateTemporaryRoot();
        try
        {
            var prefix = string.Concat(Enumerable.Repeat("xxx\n", 32767));
            Write(root, "a.txt", prefix + "xNeedle" + prefix + "Needle");
            var context = RuntimeV2TestContexts.CreateExecutionContext();
            var matches = new SearchMatchesSource(root, "Needle", context).Chunks.SelectMany(c => c).ToArray();
            Assert.AreEqual(2, matches.Length);
            Assert.AreEqual(32768L, matches[0].LineNumber);
            Assert.AreEqual(1L, matches[0].Utf16Column);
            Assert.AreEqual(65535L, matches[1].LineNumber);
            Assert.AreEqual(0L, matches[1].Utf16Column);
            var count = new SearchCountsSource(root, "Needle", context).Chunks.SelectMany(c => c).Single();
            Assert.AreEqual(2L, count.MatchingLineCount);
            Write(root, "a.txt", "Needle\n" + prefix + "\0");
            Assert.IsFalse(new SearchFilesSource(root, "Needle", context).Chunks.SelectMany(c => c).Any());
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    private static long MeasureNoMatchAllocation(string path, string content)
    {
        RunNoMatch(path, content);
        ForceCollection();

        var before = GC.GetAllocatedBytesForCurrentThread();
        RunNoMatch(path, content);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void RunNoMatch(string path, string content)
    {
        var rows = new SearchMatchesSource(
                Path.GetDirectoryName(path)!,
                "TODO",
                RuntimeV2TestContexts.CreateExecutionContext(),
                _ => new StringReader(content))
            .Chunks
            .SelectMany(static chunk => chunk)
            .ToArray();

        Assert.AreEqual(0, rows.Length);
    }

    private static string BuildNoMatchContent(int lineCount)
    {
        var lines = new string[lineCount];
        for (var index = 0; index < lines.Length; index++)
            lines[index] = $"ordinary line {index:D5} without the marker\n";

        return string.Concat(lines);
    }

    private static void ForceCollection()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string CreateTemporaryRoot()
    {
        return Path.Combine(Path.GetTempPath(), $"musoq-search-fast-path-{Guid.NewGuid():N}");
    }

    private static void DeleteTemporaryRoot(string root)
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
