using System.Linq;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Musoq.DataSources.Git.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Musoq.DataSources.Git.Tests.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;
using Musoq.Runtime.Helpers;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Git.Tests;

[TestClass]
public sealed class GitStarContractTests
{
    private static string StartDirectory
    {
        get
        {
            var directory = Path.GetDirectoryName(typeof(GitStarContractTests).Assembly.Location);
            return string.IsNullOrWhiteSpace(directory)
                ? throw new InvalidOperationException("The test assembly directory is unavailable.")
                : directory;
        }
    }

    [TestMethod]
    public async Task EveryGitConstructor_HasOneExactStarContract()
    {
        using var repository = Unpack("Repository5.zip");
        using var blameRepository = Unpack("BlameTestRepo.zip");
        using var remoteFixture = OfflineGitFixture.Create();
        remoteFixture.CreateLightweightTag("star-lightweight");
        remoteFixture.CreateAnnotatedTag("star-annotated", "star contract");
        var cases = CreateCases(repository.Path, blameRepository.Path, remoteFixture.ClientPath);
        var schema = new GitSchema();
        var context = CreateMetadataContext();

        StarContractAssertions.AssertConstructors(schema.GetRawConstructors(context), cases);

        foreach (var contract in cases)
        {
            var table = schema.GetTableByName(contract.MethodName, context, contract.Arguments.ToArray());
            StarContractAssertions.AssertExcludedColumnsRemainInSchema(table, contract);

            using var resultQuery = Compile(contract.Query);
            var result = resultQuery.Run();
            StarContractAssertions.AssertResult(result, contract);
        }
    }

    [TestMethod]
    public void RepositoryCollections_RemainCrossApplyAddressable()
    {
        using var repository = Unpack("Repository5.zip");
        var escapedPath = repository.Path.Escape();
        var queries = new Dictionary<string, string>
        {
            ["branches"] = $"select b.FriendlyName from git.repository('{escapedPath}') r cross apply r.Branches b",
            ["tags"] = $"select t.FriendlyName from git.repository('{escapedPath}') r cross apply r.Tags t",
            ["commits"] = $"select c.Sha from git.repository('{escapedPath}') r cross apply r.Commits c",
            ["configuration"] = $"select c.Key, c.Value from git.repository('{escapedPath}') r cross apply r.Configuration c",
            ["stashes"] = $"select s.Message from git.repository('{escapedPath}') r cross apply r.Stashes s",
            ["commit parents"] = $"select p.Sha from git.commits('{escapedPath}') c cross apply c.Parents p"
        };

        foreach (var pair in queries)
        {
            using var resultQuery = Compile(pair.Value);
            var result = resultQuery.Run().ToList();
            Assert.IsTrue(result.Count > 0, $"Git apply '{pair.Key}' returned no rows.");
        }
    }

    [TestMethod]
    public void RepositoryReferenceCollections_ArePullBasedAndRepeatable()
    {
        using var fixture = OfflineGitFixture.Create();
        OfflineGitFixture.RunGit(fixture.SeedPath, "tag", "first");
        OfflineGitFixture.RunGit(fixture.SeedPath, "tag", "second");

        using var repository = new LibGit2Sharp.Repository(fixture.SeedPath);
        var entity = new RepositoryEntity(repository);

        var firstPass = entity.Tags.Take(1).ToArray();
        var secondPass = entity.Tags.ToArray();

        Assert.HasCount(1, firstPass);
        Assert.HasCount(2, secondPass);
        Assert.AreNotSame(entity.Tags, entity.Tags);
    }

    [TestMethod]
    [DoNotParallelize]
    public void TagApply_ProvidesOneRowAtATimeAndKeepsSqlOrdinality()
    {
        using var fixture = ModernWorktreeTests.Create(out var linked);
        OfflineGitFixture.RunGit(fixture.SeedPath, "tag", "aaa-lightweight");
        OfflineGitFixture.RunGit(fixture.SeedPath, "tag", "second-lightweight");
        var context = new GitRepositoryContext(GitRepositoryLocation.Resolve(linked), new Dictionary<string, string>(),
            CancellationToken.None);
        var repository = context.Repository();

        using (GitCliProcessMetrics.BeginMeasurement())
        {
            using (var batches = new RecordApplyRows<TagEntity>(repository.Tags).GetEnumerator())
            {
                Assert.IsTrue(batches.MoveNext());
                Assert.HasCount(1, batches.Current);
                Assert.AreEqual("aaa-lightweight", batches.Current[0].FriendlyName);
            }
            var metrics = GitCliProcessMetrics.Snapshot();
            Assert.AreEqual(1L, metrics.StartedProcesses);
            Assert.AreEqual(0L, metrics.CompletedProcesses);
        }

        var sql = $"select t.FriendlyName, t.Ordinal from git.repository('{linked.Escape()}') r " +
                  "cross apply r.Tags t with ordinality";
        using var query = Compile(sql);
        var result = query.Run().ToList();
        CollectionAssert.AreEqual(new[] { "aaa-lightweight", "annotated", "second-lightweight" },
            result.Select(row => (string)row.ReadValue(0)).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, result.Select(row => (int)row.ReadValue(1)).ToArray());
    }

    [TestMethod]
    public void OuterTagApply_PreservesAnEmptyRepositoryRow()
    {
        using var fixture = OfflineGitFixture.Create();
        using var query = Compile($"select t.FriendlyName, t.Ordinal from git.repository('{fixture.SeedPath.Escape()}') r " +
                                  "outer apply r.Tags t with ordinality");
        var result = query.Run().ToList();

        Assert.HasCount(1, result);
        Assert.IsNull(result[0].ReadValue(0));
        Assert.IsNull(result[0].ReadValue(1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MarkedCommitApply_StopsAfterCancellationOnEitherBackend(bool useCli)
    {
        var linked = string.Empty;
        using var fixture = useCli ? ModernWorktreeTests.Create(out linked) : OfflineGitFixture.Create();
        var path = useCli ? linked : fixture.SeedPath;
        if (!useCli)
            OfflineGitFixture.RunGit(path, "commit", "--allow-empty", "-qm", "second commit");

        using var cancellation = new CancellationTokenSource();
        var context = new GitRepositoryContext(GitRepositoryLocation.Resolve(path), new Dictionary<string, string>(),
            cancellation.Token);
        Assert.AreEqual(useCli, context.RequiresCli);
        using var commits = new RecordApplyRows<CommitEntity>(context.Repository().Commits, cancellation.Token)
            .GetEnumerator();

        Assert.IsTrue(commits.MoveNext());
        Assert.HasCount(1, commits.Current);
        Assert.IsNotNull(commits.Current[0].Sha);
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => commits.MoveNext());
    }

    [TestMethod]
    public void BlameLines_AndDifferenceBytes_ProjectPrimitiveValues()
    {
        using var blameRepository = Unpack("BlameTestRepo.zip");
        var escapedBlamePath = blameRepository.Path.Escape();
        var blameQuery = $"select l.LineNumber, l.Content from git.blame('{escapedBlamePath}', 'test_file.txt') h cross apply h.Lines l order by l.LineNumber";
        using var blameResultQuery = Compile(blameQuery);
        var blameResult = blameResultQuery.Run().ToList();

        Assert.AreEqual(4, blameResult.Count);
        Assert.AreEqual(1, blameResult[0].ReadValue(0));
        Assert.IsInstanceOfType(blameResult[0].ReadValue(1), typeof(string));

        using var differenceRepository = Unpack("Repository4.zip");
        var escapedDifferencePath = differenceRepository.Path.Escape();
        var oldBytesQuery = $"select b.Value from git.repository('{escapedDifferencePath}') r cross apply r.DifferenceBetween(r.CommitFrom('bf85425'), r.CommitFrom('3250d89')) d cross apply d.OldContentBytes b";
        var newBytesQuery = $"select b.Value from git.repository('{escapedDifferencePath}') r cross apply r.DifferenceBetween(r.CommitFrom('3250d89'), r.CommitFrom('bf85425')) d cross apply d.NewContentBytes b";

        using var oldBytesCompiled = Compile(oldBytesQuery);
        var oldBytes = oldBytesCompiled.Run().ToList();
        using var newBytesCompiled = Compile(newBytesQuery);
        var newBytes = newBytesCompiled.Run().ToList();

        Assert.IsTrue(oldBytes.Count > 0, "OldContentBytes should expose bytes for a deleted blob.");
        Assert.IsTrue(newBytes.Count > 0, "NewContentBytes should expose bytes for an added blob.");
        foreach (var row in oldBytes.Concat(newBytes))
            Assert.IsInstanceOfType(row.ReadValue(0), typeof(byte));
    }

    private static StarContractCase[] CreateCases(
        string repositoryPath,
        string blameRepositoryPath,
        string remoteTagsRepositoryPath)
    {
        var path = repositoryPath.Escape();
        var blamePath = blameRepositoryPath.Escape();
        var remoteTagsPath = remoteTagsRepositoryPath.Escape();

        return
        [
            new(
                "worktrees", [typeof(string)], [repositoryPath], $"select * from git.worktrees('{path}')",
                [Column("Path", typeof(string)), Column("HeadSha", typeof(string)), Column("Branch", typeof(string)),
                    Column("IsBare", typeof(bool)), Column("IsDetached", typeof(bool)), Column("IsLocked", typeof(bool)),
                    Column("LockReason", typeof(string)), Column("IsPrunable", typeof(bool)), Column("PruneReason", typeof(string))], []),
            new(
                "repository",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.repository('{path}')",
                [Column("Path", typeof(string)), Column("WorkingDirectory", typeof(string))],
                ["Branches", "Tags", "Commits", "Head", "Configuration", "Information", "Stashes", "Self"]),
            new(
                "tags",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.tags('{path}')",
                [Column("FriendlyName", typeof(string)), Column("CanonicalName", typeof(string)), Column("TargetSha", typeof(string)),
                    Column("Message", typeof(string)), Column("IsAnnotated", typeof(bool))],
                ["Annotation", "Commit"]),
            new(
                "stashes",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.stashes('{path}')",
                [Column("Selector", typeof(string)), Column("Sha", typeof(string)), Column("Message", typeof(string))],
                ["Index", "WorkTree", "UntrackedFiles"]),
            new(
                "remotetags",
                [typeof(string), typeof(string)],
                [remoteTagsRepositoryPath, "origin"],
                $"select * from git.remotetags('{remoteTagsPath}', 'origin')",
                [Column("RemoteName", typeof(string)), Column("RemoteUrl", typeof(string)),
                    Column("FriendlyName", typeof(string)), Column("CanonicalName", typeof(string)),
                    Column("ObjectSha", typeof(string)), Column("PeeledSha", typeof(string)),
                    Column("IsAnnotated", typeof(bool))],
                []),
            new(
                "commits",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.commits('{path}')",
                [Column("Sha", typeof(string)), Column("Message", typeof(string)), Column("MessageShort", typeof(string)),
                    Column("Author", typeof(string)), Column("AuthorEmail", typeof(string)), Column("Committer", typeof(string)),
                    Column("CommitterEmail", typeof(string)), Column("CommittedWhen", typeof(DateTimeOffset))],
                ["Parents", "Self"]),
            new(
                "branches",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.branches('{path}')",
                [Column("FriendlyName", typeof(string)), Column("CanonicalName", typeof(string)), Column("IsRemote", typeof(bool)),
                    Column("IsTracking", typeof(bool)), Column("IsCurrentRepositoryHead", typeof(bool)),
                    Column("UpstreamBranchCanonicalName", typeof(string)), Column("RemoteName", typeof(string))],
                ["TrackedBranch", "BranchTrackingDetails", "Tip", "Commits", "ParentBranch", "Self"]),
            new(
                "filehistory",
                [typeof(string), typeof(string)],
                [repositoryPath, "*"],
                $"select * from git.filehistory('{path}', '*')",
                FileHistoryColumns(),
                []),
            new(
                "filehistory",
                [typeof(string), typeof(string), typeof(int)],
                [repositoryPath, "*", 1],
                $"select * from git.filehistory('{path}', '*', 1)",
                FileHistoryColumns(),
                []),
            new(
                "filehistory",
                [typeof(string), typeof(string), typeof(int), typeof(int)],
                [repositoryPath, "*", 0, 1],
                $"select * from git.filehistory('{path}', '*', 0, 1)",
                FileHistoryColumns(),
                []),
            new(
                "status",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.status('{path}')",
                [Column("FilePath", typeof(string)), Column("State", typeof(string)),
                    Column("IndexStatus", typeof(string)), Column("WorkDirStatus", typeof(string))],
                []),
            new(
                "remotes",
                [typeof(string)],
                [repositoryPath],
                $"select * from git.remotes('{path}')",
                [Column("Name", typeof(string)), Column("Url", typeof(string)), Column("PushUrl", typeof(string))],
                []),
            new(
                "blame",
                [typeof(string), typeof(string)],
                [blameRepositoryPath, "test_file.txt"],
                $"select * from git.blame('{blamePath}', 'test_file.txt')",
                BlameColumns(),
                ["Lines", "Self"]),
            new(
                "blame",
                [typeof(string), typeof(string), typeof(string)],
                [blameRepositoryPath, "test_file.txt", "HEAD"],
                $"select * from git.blame('{blamePath}', 'test_file.txt', 'HEAD')",
                BlameColumns(),
                ["Lines", "Self"])
        ];
    }

    private static StarContractColumn[] FileHistoryColumns()
    {
        return
        [
            Column("CommitSha", typeof(string)), Column("Author", typeof(string)), Column("AuthorEmail", typeof(string)),
            Column("CommittedWhen", typeof(DateTimeOffset)), Column("FilePath", typeof(string)),
            Column("ChangeType", typeof(string)), Column("OldPath", typeof(string))
        ];
    }

    private static StarContractColumn[] BlameColumns()
    {
        return
        [
            Column("StartLineNumber", typeof(int)), Column("EndLineNumber", typeof(int)), Column("LineCount", typeof(int)),
            Column("CommitSha", typeof(string)), Column("Author", typeof(string)), Column("AuthorEmail", typeof(string)),
            Column("AuthorDate", typeof(DateTimeOffset)), Column("Committer", typeof(string)),
            Column("CommitterEmail", typeof(string)), Column("CommitterDate", typeof(DateTimeOffset)),
            Column("Summary", typeof(string)), Column("OriginalStartLineNumber", typeof(int?)),
            Column("OriginalFilePath", typeof(string))
        ];
    }

    private static CompiledQuery Compile(string query)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            query,
            Guid.NewGuid().ToString(),
            new GitSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    private static SourceMetadataContext CreateMetadataContext()
    {
        return new SourceMetadataContext(
            "git-star-contract",
            CancellationToken.None,
            [],
            new Dictionary<string, string>(),
            NullLogger.Instance);
    }

    private static StarContractColumn Column(string name, Type type) => new(name, type);

    private static UnpackedRepository Unpack(string fileName, [CallerMemberName] string? testName = null)
    {
        var zipPath = Path.Combine(StartDirectory, "Repositories", fileName);
        if (!File.Exists(zipPath))
            throw new InvalidOperationException($"Git fixture '{zipPath}' does not exist.");

        var root = Path.Combine(Path.GetTempPath(), "mqgt", testName ?? "GitStarContract", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ZipFile.ExtractToDirectory(zipPath, root);
        return new UnpackedRepository(root, Path.Combine(root, Path.GetFileNameWithoutExtension(fileName)));
    }

    private sealed class UnpackedRepository : IDisposable
    {
        public UnpackedRepository(string root, string path)
        {
            Root = root;
            Path = path;
        }

        public string Root { get; }
        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
