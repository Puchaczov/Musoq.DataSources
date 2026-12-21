#nullable enable

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Tests.Infrastructure;
using Musoq.DataSources.Search.Sources;

namespace Musoq.DataSources.Search.Tests.Sources;

[TestClass]
public sealed class TypedSearchSourceTests
{
    [TestMethod]
    public void MultilineSpansTrackPhysicalLinesAcrossRecordsAndGaps()
    {
        var root = CreateFixture(("hit.txt", "BEGIN\n\nxTODO\nTODO\nEND\nBEGIN\nTODO\nEND\n"));
        try
        {
            using var rowsQuery = Compile($"select s.LineNumber, s.Utf16Column from search.matches(" +
                $"'{EscapeSql(root)}', 'TODO', (Text:(Mode:'regex'), Records:(Mode:'bounded-multiline'," +
                "MaxBytes:512, StartDelimiter:'BEGIN', EndDelimiter:'END'))) s order by s.LineNumber");
            var rows = rowsQuery.Run().ToList();
            CollectionAssert.AreEqual(new long[] { 3, 4, 7 },
                rows.Select(r => (long)r.ReadValue(0)).ToArray());
            CollectionAssert.AreEqual(new long[] { 1, 0, 0 },
                rows.Select(r => (long)r.ReadValue(1)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void ManyRegexSpansKeepLabelsAndOriginalByteOffsetsAcrossBuffers()
    {
        var root = CreateFixture(("hit.txt", new string('x', 70000) + "ŻTODO\r\nhi"));
        try
        {
            using var rowsQuery = Compile($"select s.PatternId, s.ByteOffset, s.MatchText from search.many(" +
                $"'{EscapeSql(root)}', array {{(Id:'a',Pattern:'TODO',Mode:'regex')," +
                "(Id:'b',Pattern:'hi',Mode:'regex')}) s order by s.PatternId");
            var rows = rowsQuery.Run().ToList();
            Assert.AreEqual(2, rows.Count);
            Assert.AreEqual("a", rows[0].ReadValue(0));
            Assert.AreEqual(70002L, rows[0].ReadValue(1));
            Assert.AreEqual(70008L, rows[1].ReadValue(1));
            Assert.AreEqual("hi", rows[1].ReadValue(2));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void RegexLinesKeepSplitCrLfAndUnterminatedTextWithoutOffsets()
    {
        var first = new string('x', 70000) + " TODO TODO\r\n";
        var root = CreateFixture(("hit.txt", first + "TODO"));
        try
        {
            using var linesQuery = Compile($"select s.LineText, s.OccurrenceCount from search.lines(" +
                $"'{EscapeSql(root)}', 'TODO', (Text:(Mode:'regex'))) s order by s.LineNumber");
            var lines = linesQuery.Run().ToList();
            Assert.AreEqual(2, lines.Count);
            Assert.AreEqual(first, lines[0].ReadValue(0));
            Assert.AreEqual(2L, lines[0].ReadValue(1));
            Assert.AreEqual("TODO", lines[1].ReadValue(0));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void WholeWordCountAndFilesRetryInsideRejectedMatches()
    {
        var root = CreateFixture(("hit.txt", "xa-a-a\r\nxa-a-a"), ("miss.txt", "xa-a"));
        try
        {
            var args = $"('{EscapeSql(root)}', 'a-a', (Text:(Mode:'regex', WholeWord:true))) s";
            using var countsQuery = Compile("select s.OccurrenceCount from search.counts" + args);
            var counts = countsQuery.Run();
            using var filesQuery = Compile("select s.Path from search.files" + args);
            var files = filesQuery.Run().ToList();
            Assert.AreEqual(2L, counts.Sum(row => Convert.ToInt64(row.ReadValue(0))));
            Assert.AreEqual(1, files.Count);
            Assert.AreEqual("hit.txt", files[0].ReadValue(0));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedMatches_ShouldUseExplicitInsensitiveCaseAndSourceMatchText()
    {
        var root = CreateFixture(("alpha.txt", "prefix TODO suffix\n"));
        try
        {
            using var resultQuery = Compile(
                    $"select m.Path, m.MatchText from search.matches(" +
                    $"'{EscapeSql(root)}', 'todo', " +
                    "(Text: (CaseMode: 'insensitive'))) m");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("alpha.txt", result[0].ReadValue(0));
            Assert.AreEqual("TODO", result[0].ReadValue(1));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedOptions_ShouldKeepSimpleTextDefaultsAndRecursiveScope()
    {
        var root = CreateFixture(
            ("top.txt", "TODO\n"),
            ("nested/child.txt", "TODO\n"),
            ("nested/none.txt", "DONE\n"));
        try
        {
            using var simpleQuery = Compile(
                    $"select m.Path from search.matches('{EscapeSql(root)}', 'TODO') m order by m.Path");
            var simple = simpleQuery.Run().ToList();
            using var explicitDefaultsQuery = Compile(
                    $"select m.Path from search.matches('{EscapeSql(root)}', 'TODO', " +
                    "(Text: (CaseMode: 'sensitive', Encoding: 'auto', WholeWord: false), " +
                    "Scope: (Recursive: true))) m order by m.Path");
            var explicitDefaults = explicitDefaultsQuery.Run();

            CollectionAssert.AreEqual(
                simple.Select(row => (string)row.ReadValue(0)).ToArray(),
                explicitDefaults.Select(row => (string)row.ReadValue(0)).ToArray());
            CollectionAssert.AreEqual(
                new[] { "nested/child.txt", "top.txt" },
                simple.Select(row => (string)row.ReadValue(0)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedSinglePattern_ShouldUseRegexModeAndRecordOptions()
    {
        var root = CreateFixture(("alpha.txt", "before ISSUE-42 after\n"));
        try
        {
            using var resultQuery = Compile(
                    $"select m.MatchText from search.matches('{EscapeSql(root)}', " +
                    "'ISSUE-([0-9]+)', (Text: (Mode: 'regex'), " +
                    "Records: (Mode: 'physical-line', MaxBytes: 1024))) m");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("ISSUE-42", result[0].ReadValue(0));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedOptions_ShouldRejectRecordsForLiteralWithExactPath()
    {
        var exception = Assert.ThrowsException<Musoq.Schema.Diagnostics.DataSourceException>(() =>
            new SearchMatchesTypedSource(
                "fixture",
                "TODO",
                new SearchMatchOptionsInput(records: new SearchRecordsInput()),
                RuntimeV2TestContexts.CreateExecutionContext()));

        Assert.AreEqual("records", exception.Report.ArgumentName);
    }

    [TestMethod]
    public void TypedOptions_ShouldRejectUnconfiguredGlobalRulesWithExactPath()
    {
        var exception = Assert.ThrowsException<Musoq.Schema.Diagnostics.DataSourceException>(() =>
            new SearchMatchesTypedSource(
                "fixture",
                "TODO",
                new SearchMatchOptionsInput(
                    scope: new SearchScopeInput(globalIgnoreRules: new[] { "*.tmp" })),
                RuntimeV2TestContexts.CreateExecutionContext()));

        Assert.AreEqual("scope.globalIgnoreRules", exception.Report.ArgumentName);
    }

    [TestMethod]
    public void TypedOptions_ShouldRequireRulesForConfiguredGlobalIgnores()
    {
        var exception = Assert.ThrowsException<Musoq.Schema.Diagnostics.DataSourceException>(() =>
            new SearchMatchesTypedSource(
                "fixture",
                "TODO",
                new SearchMatchOptionsInput(
                    scope: new SearchScopeInput(globalIgnores: "configured")),
                RuntimeV2TestContexts.CreateExecutionContext()));

        Assert.AreEqual("scope.globalIgnoreRules", exception.Report.ArgumentName);
    }

    [TestMethod]
    public void TypedCountsAndAudit_ShouldExposeExactNegativeEvidence()
    {
        var root = CreateFixture(
            ("match.txt", "TODO TODO\n"),
            ("none.txt", "DONE\n"));
        try
        {
            using var countsQuery = Compile(
                    $"select c.Path, c.OccurrenceCount, c.Complete from search.counts(" +
                    $"'{EscapeSql(root)}', 'TODO', (Scope: (Recursive: true))) c order by c.Path");
            var counts = countsQuery.Run().ToList();
            using var auditQuery = Compile(
                    $"select a.Complete, a.CountsExact, a.ScopeExhausted, a.Occurrences " +
                    $"from search.audit('{EscapeSql(root)}', 'TODO', (Scope: (Recursive: true))) a");
            var audit = auditQuery.Run().ToList();

            Assert.AreEqual(2, counts.Count);
            Assert.AreEqual("match.txt", counts[0].ReadValue(0));
            Assert.AreEqual(2L, counts[0].ReadValue(1));
            Assert.AreEqual(true, counts[0].ReadValue(2));
            Assert.AreEqual("none.txt", counts[1].ReadValue(0));
            Assert.AreEqual(0L, counts[1].ReadValue(1));
            Assert.AreEqual(true, counts[1].ReadValue(2));

            Assert.AreEqual(1, audit.Count);
            Assert.AreEqual(true, audit[0].ReadValue(0));
            Assert.AreEqual(true, audit[0].ReadValue(1));
            Assert.AreEqual(true, audit[0].ReadValue(2));
            Assert.AreEqual(2L, audit[0].ReadValue(3));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedMany_ShouldAcceptInlinePatternArray()
    {
        var root = CreateFixture(("alpha.txt", "TODO FIXME\n"));
        try
        {
            using var resultQuery = Compile(
                    $"select m.PatternId, m.MatchText from search.many(" +
                    $"'{EscapeSql(root)}', array {{" +
                    "(Id: 'todo', Pattern: 'TODO')," +
                    "(Id: 'fixme', Pattern: 'FIXME')" +
                    "}) m order by m.PatternId");
            var result = resultQuery.Run();

            CollectionAssert.AreEqual(
                new[] { "fixme", "todo" },
                result.Select(row => (string)row.ReadValue(0)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedMany_ShouldScanLiteralAndRegexPatternsFromOneRequest()
    {
        var root = CreateFixture(("alpha.txt", "TODO ISSUE-42 TODO\n"));
        try
        {
            using var resultQuery = Compile(
                    $"select m.PatternId, m.MatchText, m.LineNumber from search.many(" +
                    $"'{EscapeSql(root)}', array {{" +
                    "(Id: 'todo', Pattern: 'TODO')," +
                    "(Id: 'issue', Pattern: 'ISSUE-[0-9]+', Mode: 'regex')" +
                    "}) m order by m.PatternId, m.MatchIndex");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(3, result.Count);
            CollectionAssert.AreEqual(
                new[] { "ISSUE-42", "TODO", "TODO" },
                result.Select(row => (string)row.ReadValue(1)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedMany_ShouldPreserveSourceSpellingForInsensitiveLiterals()
    {
        var root = CreateFixture(("alpha.txt", "todo TODO ToDo\n"));
        try
        {
            using var resultQuery = Compile(
                    $"select m.MatchIndex, m.MatchText from search.many(" +
                    $"'{EscapeSql(root)}', array {{ (Id: 'todo', Pattern: 'todo') }}, " +
                    "(Text: (CaseMode: 'insensitive'))) m order by m.MatchIndex");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(3, result.Count);
            CollectionAssert.AreEqual(
                new[] { "todo", "TODO", "ToDo" },
                result.Select(row => (string)row.ReadValue(1)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedMany_ShouldRetainBoundedContextForLiteralAndRegexRows()
    {
        var root = CreateFixture(("alpha.txt", "before\nTODO ISSUE-42\nafter\n"));
        try
        {
            using var resultQuery = Compile(
                    $"select m.PatternId, m.MatchText, c.RelativeLine, c.LineText from search.many(" +
                    $"'{EscapeSql(root)}', array {{" +
                    "(Id: 'todo', Pattern: 'TODO')," +
                    "(Id: 'issue', Pattern: 'ISSUE-[0-9]+', Mode: 'regex')" +
                    "}, (Context: (BeforeLines: 1, AfterLines: 1))) m " +
                    "cross apply m.Context c order by m.PatternId, c.RelativeLine");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(4, result.Count);
            CollectionAssert.AreEqual(
                new[] { "-1", "1", "-1", "1" },
                result.Select(row => row.ReadValue(2).ToString()).ToArray());
            CollectionAssert.AreEqual(
                new[] { "before\n", "after\n", "before\n", "after\n" },
                result.Select(row => (string)row.ReadValue(3)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedBytes_ShouldUseHexPatternAndTypedWindow()
    {
        var root = CreateFixture(("alpha.bin", "xTODOy"));
        try
        {
            using var resultQuery = Compile(
                    $"select b.Path, b.ByteOffset, b.WindowByteLength from search.bytes(" +
                    $"'{EscapeSql(root)}', '54 4f 44 4f', " +
                    "(Window: (BeforeBytes: 1, AfterBytes: 1))) b");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("alpha.bin", result[0].ReadValue(0));
            Assert.AreEqual(1L, result[0].ReadValue(1));
            Assert.AreEqual(6L, result[0].ReadValue(2));
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    [TestMethod]
    public void TypedScope_ShouldExcludeHiddenEntriesUnlessExplicitlyEnabled()
    {
        var root = CreateFixture(
            ("visible.txt", "TODO\n"),
            (".hidden.txt", "TODO\n"),
            (".hidden-dir/nested.txt", "TODO\n"));
        try
        {
            using var defaultResultQuery = Compile(
                    $"select m.Path from search.matches('{EscapeSql(root)}', 'TODO') m order by m.Path");
            var defaultResult = defaultResultQuery.Run();
            using var hiddenResultQuery = Compile(
                    $"select m.Path from search.matches('{EscapeSql(root)}', 'TODO', " +
                    "(Scope: (HiddenEntries: true))) m order by m.Path");
            var hiddenResult = hiddenResultQuery.Run();

            CollectionAssert.AreEqual(new[] { "visible.txt" },
                defaultResult.Select(row => (string)row.ReadValue(0)).ToArray());
            CollectionAssert.AreEqual(
                new[] { ".hidden-dir/nested.txt", ".hidden.txt", "visible.txt" },
                hiddenResult.Select(row => (string)row.ReadValue(0)).ToArray());
        }
        finally
        {
            DeleteFixture(root);
        }
    }

    private static CompiledQuery Compile(string query)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            query,
            Guid.NewGuid().ToString(),
            new SearchSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    private static string CreateFixture(params (string RelativePath, string Content)[] files)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"musoq-search-typed-{Guid.NewGuid():N}");
        foreach (var file in files)
        {
            var path = Path.Combine(root, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Content);
        }

        return root;
    }

    private static string EscapeSql(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "''", StringComparison.Ordinal);
    }

    private static void DeleteFixture(string root)
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
