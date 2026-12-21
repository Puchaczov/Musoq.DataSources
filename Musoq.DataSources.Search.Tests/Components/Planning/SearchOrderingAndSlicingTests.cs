#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;
using Musoq.Schema.Optimization;

using Musoq.DataSources.Search.Sources;

using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Components.Traversal;

using Musoq.DataSources.Search.Tests.Infrastructure;

namespace Musoq.DataSources.Search.Tests.Components.Planning;

[TestClass]
public sealed class SearchOrderingAndSlicingTests
{
    [TestMethod]
    public void Planner_ShouldAcceptSliceWhenPredicateAndOrderAreFullySatisfied()
    {
        var predicate = Compare(
            SourcePredicateComparisonOperator.GreaterOrEqual,
            "m.LineNumber",
            2L);
        var result = Plan(
            predicate,
            orderBy: [],
            skip: 1,
            take: 2);

        Assert.AreSame(predicate, result.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(1L, result.AcceptedSkip);
        Assert.IsNull(result.ResidualSkip);
        Assert.AreEqual(2L, result.AcceptedTake);
        Assert.IsNull(result.ResidualTake);
        Assert.AreEqual(result.AcceptedSkip, result.ExecutionPlan.AcceptedSkip);
        Assert.AreEqual(result.AcceptedTake, result.ExecutionPlan.AcceptedTake);
    }

    [TestMethod]
    public void Planner_ShouldKeepSliceResidualWhenPredicateOrOrderIsNotFullySatisfied()
    {
        var predicate = Compare(
            SourcePredicateComparisonOperator.Equal,
            "m.MatchText",
            "TODO");
        var order = new OrderByExpression(
            new SourceColumnRef("m.Path"),
            OrderDirection.Descending);
        var result = Plan(
            predicate,
            orderBy: [order],
            skip: 1,
            take: 2);

        Assert.IsNull(result.AcceptedPredicate);
        Assert.AreSame(predicate, result.ResidualPredicate);
        Assert.AreEqual(0, result.AcceptedOrderBy.Count);
        CollectionAssert.AreEqual(new[] { order }, result.ResidualOrderBy.ToArray());
        Assert.IsNull(result.AcceptedSkip);
        Assert.AreEqual(1L, result.ResidualSkip);
        Assert.IsNull(result.AcceptedTake);
        Assert.AreEqual(2L, result.ResidualTake);
        Assert.IsFalse(result.ExecutionPlan.AcceptedSkip.HasValue);
        Assert.IsFalse(result.ExecutionPlan.AcceptedTake.HasValue);
    }

    [TestMethod]
    public void AcceptedSlice_ShouldApplyAfterAcceptedPredicate()
    {
        var root = CreateTemporaryRoot();
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "fixture.txt"), "TODO TODO TODO\n");
            var predicate = Compare(
                SourcePredicateComparisonOperator.GreaterOrEqual,
                "m.MatchIndex",
                1L);
            var plan = new SourceExecutionPlan
            {
                Identity = Identity(),
                AcceptedPredicate = predicate,
                Properties = new Dictionary<string, object?>
                {
                    [Common.TypedPredicatePlan.PropertyName] = Search.Components.Planning.SearchSourcePlanner.BindPredicate("matches", predicate)
                },
                AcceptedSkip = 1,
                AcceptedTake = 1
            };

            var rows = new SearchMatchesSource(
                    SearchRequest.Create(root, "TODO"),
                    RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan))
                .Chunks
                .SelectMany(static chunk => chunk)
                .ToArray();

            Assert.AreEqual(1, rows.Length);
            Assert.AreEqual(2L, rows[0].MatchIndex);
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void AcceptedTake_ShouldBeGlobalAcrossFileSinks()
    {
        var root = CreateTemporaryRoot();
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "first.txt"), "TODO\n");
            File.WriteAllText(Path.Combine(root, "second.txt"), "TODO\n");
            var plan = new SourceExecutionPlan
            {
                Identity = Identity(),
                AcceptedTake = 1
            };

            var rows = new SearchMatchesSource(
                    SearchRequest.Create(root, "TODO"),
                    RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan))
                .Chunks
                .SelectMany(static chunk => chunk)
                .ToArray();

            Assert.AreEqual(1, rows.Length);
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    [DataRow(1, 1, 1)]
    [DataRow(10, 1, 10)]
    [DataRow(10, 2, 5)]
    public async Task AcceptedTake_ShouldDeliverSparseBlocksBeforeEof(int take, int fileCount, int matchesPerFile)
    {
        var root = CreateTemporaryRoot();
        using var releaseTail = new ManualResetEventSlim();
        var readers = new Dictionary<string, GatedTailReader>(StringComparer.Ordinal);
        var firstRows = new TaskCompletionSource<long[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Directory.CreateDirectory(root);
            for (var index = 0; index < fileCount; index++)
            {
                var name = $"file-{index}.txt";
                File.WriteAllText(Path.Combine(root, name), "fixture");
                readers.Add(name, new GatedTailReader(
                    string.Concat(Enumerable.Repeat("TODO\n", matchesPerFile)), releaseTail));
            }

            var plan = new SourceExecutionPlan { Identity = Identity(), AcceptedTake = take };
            var source = new SearchMatchesSource(
                SearchRequest.Create(root, "TODO"),
                RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan),
                path => readers[Path.GetFileName(path)],
                parallelOptions: new SearchFileParallelOptions(
                    fileCount, fileCount * 2, outputOrder: SearchFileOutputOrder.CompletionOrder));
            var query = Task.Run(() =>
            {
                var lines = new List<long>();
                foreach (var chunk in source.Chunks)
                {
                    lines.AddRange(chunk.Select(static row => row.LineNumber));
                    if (lines.Count >= take)
                        firstRows.TrySetResult(lines.ToArray());
                }

                firstRows.TrySetResult(lines.ToArray());
            });

            try
            {
                var lines = await firstRows.Task.WaitAsync(TimeSpan.FromSeconds(10));
                CollectionAssert.AreEqual(
                    Enumerable.Range(1, matchesPerFile).SelectMany(line => Enumerable.Repeat((long)line, fileCount)).ToArray(),
                    lines.OrderBy(static line => line).ToArray());
                Assert.IsTrue(readers.Values.All(static reader => !reader.ReachedEof));
                if (fileCount == 1)
                {
                    await query.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.IsTrue(readers.Values.Single().Disposed);
                }
            }
            finally
            {
                releaseTail.Set();
                await query.WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.IsTrue(readers.Values.All(static reader => reader.Disposed));
            Assert.AreEqual(SearchOutcome.QuerySatisfied, source.LastExecution!.Outcome);
            Assert.IsFalse(source.LastExecution.CountsExact);
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void AcceptedTake_ShouldRejectMutationBeforePublishingAnEarlyChunk()
    {
        var root = CreateTemporaryRoot();
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "fixture.txt"), "TODO\n");
            using var hooks = SearchTestHooks.Install(new()
            {
                AfterObservation = path => File.AppendAllText(path, "changed")
            });
            var plan = new SourceExecutionPlan { Identity = Identity(), AcceptedTake = 1 };
            var source = new SearchMatchesSource(
                root, "TODO", RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan),
                _ => new StringReader("TODO\n"));
            using var rows = source.Chunks.GetEnumerator();

            Assert.ThrowsException<SearchSourceChangedException>(() => rows.MoveNext());
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void EnoughRowsInEveryHead_ShouldBoundReadsAndOpens(bool regex, bool completion)
    {
        var root = CreateTemporaryRoot();
        using var release = new ManualResetEventSlim();
        release.Set();
        try
        {
            Directory.CreateDirectory(root);
            for (var i = 0; i < 12; i++) File.WriteAllText(Path.Combine(root, $"{i}.txt"), "synthetic");
            var readers = new global::System.Collections.Concurrent.ConcurrentBag<GatedTailReader>();
            var plan = new SourceExecutionPlan { Identity = Identity(), AcceptedSkip = 1, AcceptedTake = 1 };
            var counters = new SearchScopeCounters();
            var source = new SearchMatchesSource(
                regex ? SearchRequest.CreateRegex(root, "TO[D]O") : SearchRequest.Create(root, "TODO"),
                RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan),
                _ =>
                {
                    var reader = new GatedTailReader("TODO\nTODO\n", release);
                    readers.Add(reader);
                    return reader;
                }, counters, new SearchFileParallelOptions(2, 4, bufferedChunksPerFile: 1,
                    outputOrder: completion ? SearchFileOutputOrder.CompletionOrder : SearchFileOutputOrder.FileEnumerationOrder));
            Assert.AreEqual(2L, source.Chunks.SelectMany(c => c).Single().LineNumber);
            Assert.IsTrue(counters.CandidatesYielded <= 4);
            Assert.IsTrue(readers.Count is 1 or 2);
            Assert.IsTrue(readers.All(r => r.Disposed && !r.ReachedEof));
            Assert.AreEqual(SearchOutcome.QuerySatisfied, source.LastExecution!.Outcome);
            Assert.IsFalse(source.LastExecution.CountsExact);
        }
        finally { DeleteTemporaryRoot(root); }
    }

    [TestMethod]
    public async Task CompletionOrder_ShouldReleaseTheInFlightReaderAfterOtherFileSatisfiesDemand()
    {
        var root = CreateTemporaryRoot();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = new GatedTailReader("no hit\n", release, entered);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "one.txt"), "fixture");
            File.WriteAllText(Path.Combine(root, "two.txt"), "fixture");
            var plan = new SourceExecutionPlan { Identity = Identity(), AcceptedTake = 1 };
            var source = new SearchMatchesSource(SearchRequest.Create(root, "TODO"),
                RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan),
                path =>
                {
                    if (Path.GetFileName(path) == "one.txt") return blocked;
                    Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
                    return new StringReader("TODO\n");
                }, parallelOptions: new SearchFileParallelOptions(2, 2, outputOrder: SearchFileOutputOrder.CompletionOrder));
            var first = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            var drain = Task.Run(() =>
            {
                foreach (var chunk in source.Chunks) first.TrySetResult(chunk.Single().LineNumber);
            });
            try
            {
                Assert.AreEqual(1L, await first.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.IsFalse(blocked.Disposed);
            }
            finally
            {
                release.Set();
                await drain.WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.IsTrue(blocked.Disposed);
            Assert.AreEqual(SearchOutcome.QuerySatisfied, source.LastExecution!.Outcome);
        }
        finally
        {
            release.Set();
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public async Task CancellationWhileWaitingForAnotherBlock_ShouldCloseReaderWithoutClaimingTake()
    {
        var root = CreateTemporaryRoot();
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var reader = new GatedTailReader("no hit\n", release, entered);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "fixture.txt"), "fixture");
            var plan = new SourceExecutionPlan { Identity = Identity(), AcceptedTake = 1 };
            var source = new SearchMatchesSource(root, "TODO",
                RuntimeV2TestContexts.CreateExecutionContext(cancel.Token, executionPlan: plan), _ => reader);
            var drain = Task.Run(() =>
            {
                try { return source.Chunks.SelectMany(c => c).Count(); }
                catch (OperationCanceledException) { return 0; }
            });
            try
            {
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
                cancel.Cancel();
            }
            finally { release.Set(); }

            Assert.AreEqual(0, await drain.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.IsTrue(reader.Disposed);
            Assert.AreEqual(SearchOutcome.Failed, source.LastExecution!.Outcome);
            Assert.IsFalse(source.LastExecution.CountsExact);
        }
        finally
        {
            release.Set();
            DeleteTemporaryRoot(root);
        }
    }

    private sealed class GatedTailReader(string head, ManualResetEventSlim releaseTail, ManualResetEventSlim? entered = null) : TextReader
    {
        private bool _deliveredHead;

        public bool ReachedEof { get; private set; }

        public bool Disposed { get; private set; }

        public override int Read(char[] buffer, int index, int count)
        {
            if (!_deliveredHead)
            {
                _deliveredHead = true;
                head.CopyTo(0, buffer, index, head.Length);
                return head.Length;
            }

            entered?.Set();
            releaseTail.Wait();
            ReachedEof = true;
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [TestMethod]
    public void CompiledResidualFilter_ShouldRunBeforeTake()
    {
        var root = CreateTemporaryRoot();
        var escapedRoot = Escape(root);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "fixture.txt"), "first TODO\nsecond TODO");

            using var resultQuery = Compile(
                    $"select l.LineNumber from search.lines('{escapedRoot}', 'TODO') l " +
                    "where l.LineText = 'second TODO' take 1");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(2L, result[0].ReadValue(0));
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void CompiledDescendingGlobalOrder_ShouldRemainCorrect()
    {
        var root = CreateTemporaryRoot();
        var escapedRoot = Escape(root);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "alpha.txt"), "TODO TODO\n");
            File.WriteAllText(Path.Combine(root, "beta.txt"), "TODO\n");

            using var resultQuery = Compile(
                    $"select m.Path, m.MatchIndex from search.matches('{escapedRoot}', 'TODO') m " +
                    "order by m.Path desc, m.MatchIndex desc");
            var result = resultQuery.Run();

            CollectionAssert.AreEqual(
                new[] { "beta.txt:0", "alpha.txt:1", "alpha.txt:0" },
                result.Select(row => $"{row.ReadValue(0)}:{row.ReadValue(1)}").ToArray());
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void CompiledOrderedQuery_ShouldRemainDeterministicAcrossParallelRuns()
    {
        var root = CreateTemporaryRoot();
        var escapedRoot = Escape(root);
        try
        {
            Directory.CreateDirectory(root);
            var expected = new List<string>();
            for (var fileIndex = 0; fileIndex < 12; fileIndex++)
            {
                var path = $"file-{fileIndex:D2}.txt";
                var occurrenceCount = fileIndex % 4 + 1;
                File.WriteAllText(
                    Path.Combine(root, path),
                    string.Concat(Enumerable.Repeat("TODO ", occurrenceCount)));
                for (var matchIndex = 0; matchIndex < occurrenceCount; matchIndex++)
                    expected.Add($"{path}:{matchIndex}");
            }

            string[]? first = null;
            for (var run = 0; run < 3; run++)
            {
                using var resultQuery = Compile(
                        $"select m.Path, m.MatchIndex from search.matches('{escapedRoot}', 'TODO') m " +
                        "order by m.Path, m.MatchIndex");
                var result = resultQuery.Run();
                var actual = result
                    .Select(row => $"{row.ReadValue(0)}:{row.ReadValue(1)}")
                    .ToArray();

                CollectionAssert.AreEqual(expected.ToArray(), actual);
                first ??= actual;
                CollectionAssert.AreEqual(first, actual);
            }
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void CompiledTieOrder_ShouldRetainEveryOccurrence()
    {
        var root = CreateTemporaryRoot();
        var escapedRoot = Escape(root);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "fixture.txt"), "TODO TODO\n");

            using var resultQuery = Compile(
                    $"select m.MatchIndex, m.LineNumber from search.matches('{escapedRoot}', 'TODO') m " +
                    "order by m.LineNumber");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(2, result.Count);
            CollectionAssert.AreEqual(
                new long[] { 0, 1 },
                result.Select(row => (long)row.ReadValue(0)).ToArray());
            Assert.IsTrue(result.All(row => (long)row.ReadValue(1) == 1));
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void CompiledTakeZero_ShouldReturnNoRows()
    {
        var root = CreateTemporaryRoot();
        var escapedRoot = Escape(root);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "fixture.txt"), "TODO\n");

            using var resultQuery = Compile(
                    $"select m.Path from search.matches('{escapedRoot}', 'TODO') m take 0");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(0, result.Count);
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [TestMethod]
    public void CompiledTakeAfterJoin_ShouldNotTruncateJoinInputs()
    {
        var root = CreateTemporaryRoot();
        var escapedRoot = Escape(root);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "first.txt"), "NONE\n");
            File.WriteAllText(Path.Combine(root, "second.txt"), "NONE\n");

            var sourceOrder = new SearchPathsSource(
                    root,
                    RuntimeV2TestContexts.CreateExecutionContext())
                .Chunks
                .SelectMany(static chunk => chunk)
                .Select(static row => row.Path)
                .ToArray();
            Assert.AreEqual(2, sourceOrder.Length);

            File.WriteAllText(
                Path.Combine(root, sourceOrder[1].Replace('/', Path.DirectorySeparatorChar)),
                "TODO\n");

            using var resultQuery = Compile(
                    $"select p.Path, m.Path from search.paths('{escapedRoot}') p " +
                    $"inner join search.matches('{escapedRoot}', 'TODO') m on p.Path = m.Path " +
                    "take 1");
            var result = resultQuery.Run().ToList();

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(sourceOrder[1], result[0].ReadValue(0));
            Assert.AreEqual(sourceOrder[1], result[0].ReadValue(1));
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    private static SourcePlanResult Plan(
        SourcePredicateExpression? predicate,
        IReadOnlyList<OrderByExpression> orderBy,
        long? skip,
        long? take)
    {
        return new SearchSchema().TryPlanSource(
            "matches",
            new SourcePlanRequest
            {
                Identity = Identity(),
                Predicate = predicate,
                OrderBy = orderBy,
                Skip = skip,
                Take = take
            });
    }

    private static SourcePredicateComparison Compare(
        SourcePredicateComparisonOperator op,
        string column,
        object? value)
    {
        return new SourcePredicateComparison(
            op,
            new SourcePredicateColumn(new SourceColumnRef(column)),
            new SourcePredicateLiteral(value));
    }

    private static SourceIdentity Identity()
    {
        return new SourceIdentity("search", "matches", "ordering-tests", "m");
    }

    private static CompiledQuery Compile(string query)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            query,
            Guid.NewGuid().ToString(),
            new SearchSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    private static string CreateTemporaryRoot()
    {
        return Path.Combine(Path.GetTempPath(), $"musoq-search-ordering-{Guid.NewGuid():N}");
    }

    private static string Escape(string path)
    {
        return path.Replace("\\", "\\\\", StringComparison.Ordinal);
    }

    private static void DeleteTemporaryRoot(string root)
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
