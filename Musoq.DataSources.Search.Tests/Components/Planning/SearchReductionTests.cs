#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Tests.Infrastructure;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.Search.Tests.Components.Planning;

[TestClass]
public sealed class SearchReductionTests
{
    [TestMethod]
    [DataRow("", 1L, 3L)]
    [DataRow(" skip 1", 2L, 2L)]
    [DataRow(" where m.LineNumber > 2", 3L, 1L)]
    [DataRow(" order by m.LineNumber desc", 30002L, 1L)]
    public void FirstLinePreservesOccurrencesAndValidatesTail(string clause, long number, long occurrences)
    {
        var root = Directory.CreateTempSubdirectory("search-prefix-");
        try
        {
            var file = Path.Combine(root.FullName, "a.txt");
            File.WriteAllText(file, "hit hit hit\r\nhit hit\n" + string.Concat(Enumerable.Repeat("hit\n", 30000)));
            var sql = "select m.LineNumber, m.OccurrenceCount from search.lines(" +
                      $"r'{file.Replace("'", "''")}', 'hit') m{clause} take 1";
            using var query = InstanceCreatorHelpers.CompileForExecution(
                sql, Guid.NewGuid().ToString(), new SearchSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
            long replays = 0;
            using var hooks = SearchTestHooks.Install(new SearchTestHooksState
            {
                Measure = (key, n) =>
                {
                    if (key == "replays") Interlocked.Add(ref replays, n);
                }
            });
            var row = query.Run().Single();
            Assert.AreEqual(number, row.GetValue<long>(0));
            Assert.AreEqual(occurrences, row.GetValue<long>(1));
            if (number <= 2)
                Assert.AreEqual(0L, replays);
            File.AppendAllText(file, "\0");
            Assert.IsFalse(query.Run().Any());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [TestMethod]
    [DataRow("lines", "nOtIcE", "", 2L)]
    [DataRow("matches", "NoTiCe", "", 3L)]
    [DataRow("matches", "noTice", "λ", 3L)]
    [DataRow("matches", "Λ", "λ", 1L)]
    [DataRow("matches", "tiTle", "", 0L)]
    [DataRow("matches", "noTice", "\0", 0L)]
    [DataRow("matches", "AA", "", 1L)]
    public void MixedCaseCountsRespectBlockBoundariesAndUnicodeFallback(
        string source, string needle, string tail, long expected)
    {
        var root = Directory.CreateTempSubdirectory("search-case-");
        try
        {
            var file = Path.Combine(root.FullName, "a.txt");
            File.WriteAllText(file, new string('x', 65533) + "noTicEnotice\r\nAAA\nNOTICE" + tail);
            var location = file.Replace("'", "''");
            var sql = $"select Count(*) from search.{source}(r'{location}', '{needle}', " +
                      "(Text: (CaseMode: 'insensitive'))) m";
            using var query = InstanceCreatorHelpers.CompileForExecution(
                sql, Guid.NewGuid().ToString(), new SearchSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
            Assert.AreEqual(expected, query.Run().Single().GetValue<long>(0));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [TestMethod]
    [DataRow("lines", "abc", "", "", 2L, true)]
    [DataRow("matches", "abc", "", "", 3L, true)]
    [DataRow("files", "abc", "", "", 1L, true)]
    [DataRow("lines", "xyz", "", "", 0L, true)]
    [DataRow("lines", "abc", ", (Text: (Mode: 'regex'))", "", 2L, true)]
    [DataRow("lines", "xyz|abc", ", (Text: (Mode: 'regex'))", "", 2L, true)]
    [DataRow("lines", "abcd?", ", (Text: (Mode: 'regex'))", "", 2L, true)]
    [DataRow("lines", "^[a-b]{1}z?", ", (Text: (Mode: 'regex'))", "", 2L, true)]
    [DataRow("lines", "^[a-z]{3} ", ", (Text: (Mode: 'regex'))", "", 1L, true)]
    [DataRow("lines", "ABC", ", (Text: (Mode: 'regex', CaseMode: 'insensitive'))", "", 2L, true)]
    [DataRow("matches", "ab[c]", ", (Text: (Mode: 'regex'))", "", 3L, true)]
    [DataRow("lines", "abc", "", " where m.LineNumber > 1", 1L, false)]
    [DataRow("matches", "abc", "", " where m.MatchIndex > 0", 2L, false)]
    [DataRow("files", "abc", ", (Text: (Mode: 'regex'))", "", 1L, false)]
    public void CompiledCountPreservesRowSemantics(
        string source, string needle, string options, string filter, long expected, bool offered)
    {
        var root = Directory.CreateTempSubdirectory("search-count-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "a.txt"), "abc abc\r\nother\nabc");
            File.WriteAllText(Path.Combine(root.FullName, "b.txt"), "nothing");
            File.WriteAllText(Path.Combine(root.FullName, "c.txt"), "abc\n\0");
            var location = root.FullName.Replace("'", "''");
            var sql = $"select Count(*) from search.{source}(r'{location}', '{needle}'{options}) m{filter}";
            using var query = InstanceCreatorHelpers.CompileForExecution(
                sql, Guid.NewGuid().ToString(), new SearchSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
            var offers = 0L;
            using var hooks = SearchTestHooks.Install(new SearchTestHooksState
            {
                Measure = (key, n) =>
                {
                    if (key == "exactCounts") Interlocked.Add(ref offers, n);
                }
            });
            Assert.AreEqual(expected, query.Run().Single().GetValue<long>(0));
            Assert.AreEqual(offered ? 1L : 0L, offers);
            File.WriteAllText(Path.Combine(root.FullName, "a.txt"), "");
            Assert.AreEqual(0L, query.Run().Single().GetValue<long>(0));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
