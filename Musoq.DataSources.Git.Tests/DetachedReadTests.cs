using LibGit2Sharp;
using Musoq.DataSources.Git.Entities;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using Musoq.Schema.Diagnostics;

namespace Musoq.DataSources.Git.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DetachedReadTests
{
    [TestMethod]
    public void DisposingOuterScan_DoesNotCancelLazyReadsButQueryCancellationStillDoes()
    {
        using var fixture = OfflineGitFixture.Create();
        using var query = new CancellationTokenSource();
        using var stopped = new ManualResetEventSlim();
        var source = new GatedSource(fixture.SeedPath, RuntimeV2TestContexts.CreateExecutionContext(query.Token), stopped);
        RepositoryEntity row;
        using (var chunks = source.Chunks.GetEnumerator())
        {
            Assert.IsTrue(chunks.MoveNext());
            row = chunks.Current.Single();
        }
        Assert.IsTrue(stopped.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(row.Commits.Any());
        query.Cancel();
        Assert.Throws<OperationCanceledException>(() => _ = row.Head);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BlobIsPinnedAcrossMovingHeadAndBothAccessOrders(bool textFirst)
    {
        using var fixture = OfflineGitFixture.Create();
        var root = fixture.SeedPath;
        var path = Path.Combine(root, "text");
        File.WriteAllBytes(path, [0xef, 0xbb, 0xbf, 0x61, 0xff, 0x0a]);
        OfflineGitFixture.RunGit(root, "add", "text");
        OfflineGitFixture.RunGit(root, "commit", "-qm", "payload");
        var sink = new Metrics();
        var context = new GitRepositoryContext(GitRepositoryLocation.Resolve(root),
            new Dictionary<string, string>(), default, new SourceDiagnostics(sink));
        using var repository = new Repository(root);
        var library = new GitLibrary();
        var row = new RepositoryEntity(repository) { ReadContext = context };
        var diff = library.DifferenceBetween(row, library.CommitFrom(row, "HEAD~1"), library.CommitFrom(row, "HEAD")).Single();
        Assert.AreEqual("text", diff.Path);
        Assert.AreEqual(0, sink.Reads);
        File.WriteAllText(path, "later");
        OfflineGitFixture.RunGit(root, "commit", "-qam", "move head");
        if (textFirst) _ = diff.NewContent; else _ = diff.NewContentBytes;
        Assert.AreEqual("a\uFFFD\n", diff.NewContent);
        CollectionAssert.AreEqual(new byte[] { 0xef, 0xbb, 0xbf, 0x61, 0xff, 0x0a }, diff.NewContentBytes);
        Assert.AreEqual(1, sink.Reads);
    }

    private sealed class Metrics : ISourceDiagnosticsSink
    {
        public long Reads;
        public IDisposable Measure(string name, SourceDiagnosticOperation operation) => new EmptyScope();
        public void AddRowsProduced(long count) { }
        public void AddBytesRead(long count) { }
        public void AddMetric(string name, long value) { if (name == "Git.BlobReads") Reads += value; }
        private sealed class EmptyScope : IDisposable { public void Dispose() { } }
    }

    private sealed class GatedSource(string path, SourceExecutionContext context, ManualResetEventSlim stopped)
        : GitDiagnosticRowsSourceBase<RepositoryEntity>(context, "git.repository", path)
    {
        protected override long CollectRows(DiagnosticChunkWriter<RepositoryEntity> writer, CancellationToken token)
        {
            using var repository = ReadContext!.OpenNative();
            WriteChunk(writer, [new RepositoryEntity(repository)], 0);
            if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))) stopped.Set();
            return 1;
        }
    }
}
