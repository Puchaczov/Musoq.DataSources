using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Many;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Components.Text;
using Musoq.DataSources.Search.Sources;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.Search.Tests.Components.Text;

[TestClass]
public sealed class SearchReplayTests
{
    [DataTestMethod]
    [DataRow(255)]
    [DataRow(256)]
    [DataRow(257)]
    [DataRow(12000)]
    public void Replay_ShouldKeepOneLineAcrossHitLimit(int count)
    {
        WithFile("🦊" + new string('a', count) + "\r\na", path =>
        {
            var replays = 0;
            using var hooks = SearchTestHooks.Install(new SearchTestHooksState
            {
                Measure = (key, _) => { if (key == "replays") Interlocked.Increment(ref replays); }
            });
            var context = RuntimeV2TestContexts.CreateExecutionContext();
            var matches = new SearchMatchesSource(path, "a", context).Chunks.SelectMany(c => c).ToArray();
            Assert.AreEqual(count + 1, matches.Length);
            Assert.AreEqual(7L, matches[0].ByteOffset);
            Assert.AreEqual(count + 1L, matches[count - 1].Utf16Column);
            Assert.AreEqual(count + 9L, matches[count].ByteOffset);
            var lines = new SearchLinesSource(path, "a", context).Chunks.SelectMany(c => c).ToArray();
            Assert.AreEqual(2, lines.Length);
            Assert.AreEqual((long)count, lines[0].OccurrenceCount);
            Assert.AreEqual(3L, lines[0].ByteOffset);
            Assert.AreEqual("🦊" + new string('a', count) + "\r\n", lines[0].LineText);
            Assert.AreEqual(1L, lines[1].OccurrenceCount);
            Assert.AreEqual(count >= 256 ? 2 : 0, replays);
        });
    }

    [TestMethod]
    public void Replay_ShouldReleaseProvisionalTextAndRejectLateNul()
    {
        var line = "hit" + new string(' ', 40000) + "\n";
        WithFile(line + line, path =>
        {
            var context = RuntimeV2TestContexts.CreateExecutionContext();
            var rows = new SearchLinesSource(path, "hit", context).Chunks.SelectMany(c => c).ToArray();
            Assert.AreEqual(2, rows.Length);
            Assert.IsTrue(rows.All(row => row.LineText == line));
            File.WriteAllText(path, new string('a', 500) + "\n" + line + line + "\0");
            Assert.IsFalse(new SearchMatchesSource(path, "a", context).Chunks.SelectMany(c => c).Any());
        });
    }

    [DataTestMethod]
    [DataRow(65535)]
    [DataRow(131063)]
    [DataRow(131065)]
    [DataRow(131071)]
    [DataRow(262142)]
    public void LongRecord_ShouldCountSupplementaryCharactersAcrossReads(int padding)
    {
        var prefix = new string('x', padding) + "é";
        WithFile(prefix + "🦊🐈" + prefix + "🦊🐈\nz🦊🐈", path =>
        {
            var context = RuntimeV2TestContexts.CreateExecutionContext();
            var matches = new SearchMatchesSource(path, "🦊🐈", context).Chunks.SelectMany(c => c).ToArray();
            Assert.AreEqual(3, matches.Length);
            Assert.AreEqual(3L + padding + 2, matches[0].ByteOffset);
            Assert.AreEqual(8L, matches[0].ByteLength);
            Assert.AreEqual(4L, matches[0].Utf16Length);
            Assert.AreEqual(padding + 1L, matches[0].Utf16Column);
            Assert.AreEqual(2L * padding + 6, matches[1].Utf16Column);
            Assert.AreEqual(2L, matches[2].LineNumber);
            Assert.AreEqual(1L, matches[2].Utf16Column);
        });
    }

    [TestMethod]
    public void ManyReplay_ShouldPreserveDuplicateLabelsAndIndependentSelection()
    {
        WithFile(string.Concat(Enumerable.Repeat("🦊aaa\n", 9000)), path =>
        {
            var request = new SearchManyRequest([
                new SearchManyPattern("ignored", "x\n", SearchPatternMode.Literal),
                new SearchManyPattern("left", "aa", SearchPatternMode.Literal),
                new SearchManyPattern("right", "aa", SearchPatternMode.Literal),
                new SearchManyPattern("short", "a", SearchPatternMode.Literal)
            ]);
            var source = new SearchManySource(path, request, RuntimeV2TestContexts.CreateExecutionContext());
            var rows = source.Chunks.SelectMany(c => c).ToArray();
            Assert.AreEqual(45000, rows.Length);
            foreach (var id in new[] { "left", "right", "short" })
            {
                var matches = rows.Where(row => row.PatternId == id).ToArray();
                Assert.AreEqual(id == "short" ? 27000 : 9000, matches.Length);
                Assert.AreEqual(matches.Length - 1L, matches[^1].MatchIndex);
                Assert.AreEqual(9000L, matches[^1].LineNumber);
                Assert.AreEqual(id == "short" ? 4L : 2L, matches[^1].Utf16Column);
            }
        });
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DenseUnicode_ShouldAgreeWithMappedReaderIncludingMalformedTail(bool malformed)
    {
        var random = new Random(743);
        var lines = Enumerable.Range(0, 1300).Select(i =>
            new string('x', random.Next(180)) + (i % 3 == 0 ? "é🦊λλ" : "中") + (i % 2 == 0 ? "\r\n" : "\n"));
        WithFile(string.Concat(lines) + "λ", path =>
        {
            if (malformed)
            {
                using var output = new FileStream(path, FileMode.Append);
                output.WriteByte(0xff);
            }
            var context = RuntimeV2TestContexts.CreateExecutionContext();
            static TextReader Mapped(string file) => SearchTextReader.Open(file, SearchEncodingMode.Auto);
            static Array Matches(SearchMatchesSource source) => source.Chunks.SelectMany(c => c)
                .Select(r => (r.MatchIndex, r.ByteOffset, r.ByteLength, r.LineNumber, r.Utf16Column, r.MatchText)).ToArray();
            static Array Lines(SearchLinesSource source) => source.Chunks.SelectMany(c => c)
                .Select(r => (r.ByteOffset, r.LineNumber, r.LineText, r.OccurrenceCount)).ToArray();
            CollectionAssert.AreEqual(Matches(new SearchMatchesSource(path, "λ", context, Mapped)),
                Matches(new SearchMatchesSource(path, "λ", context)));
            CollectionAssert.AreEqual(Lines(new SearchLinesSource(path, "λ", context, Mapped)),
                Lines(new SearchLinesSource(path, "λ", context)));
        });
    }

    private static void WithFile(string content, Action<string> check)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, content, new UTF8Encoding(true));
            check(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
