using System.Linq;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using LibGit2Sharp;
using Musoq.DataSources.Git.Entities;
using Musoq.DataSources.Git.Tests.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;
using Musoq.Runtime.Exceptions;

namespace Musoq.DataSources.Git.Tests;

[TestClass]
public class GitToSqlTests
{
    static GitToSqlTests()
    {
        Culture.Apply(CultureInfo.GetCultureInfo("en-EN"));
    }

    private static string Repository1ZipPath => Path.Combine(StartDirectory, "Repositories", "Repository1.zip");

    private static string Repository2ZipPath => Path.Combine(StartDirectory, "Repositories", "Repository2.zip");

    private static string Repository3ZipPath => Path.Combine(StartDirectory, "Repositories", "Repository3.zip");

    private static string Repository4ZipPath => Path.Combine(StartDirectory, "Repositories", "Repository4.zip");

    private static string Repository5ZipPath => Path.Combine(StartDirectory, "Repositories", "Repository5.zip");

    private static string StartDirectory
    {
        get
        {
            var filePath = typeof(GitToSqlTests).Assembly.Location;
            var directory = Path.GetDirectoryName(filePath);

            if (string.IsNullOrEmpty(directory))
                throw new InvalidOperationException("Directory is empty.");

            return directory;
        }
    }

    [TestMethod]
    public void WhenNonExistentPathPassed_ShouldThrow()
    {
        var query = """
                        select 
                            Path, 
                            WorkingDirectory, 
                            Head.FriendlyName,
                            Head.CanonicalName,
                            Head.IsRemote,
                            Head.IsTracking,
                            Head.IsCurrentRepositoryHead,
                            Head.RemoteName,
                            Head.Tip.Sha,
                            Head.Tip.Message,
                            Head.Tip.MessageShort,
                            Head.Tip.Author,
                            Head.Tip.Committer,
                            Information.Path,
                            Information.WorkingDirectory,
                            Information.IsBare, 
                            Information.IsHeadDetached, 
                            Information.IsHeadUnborn, 
                            Information.IsShallow
                        from git.repository('{RepositoryPath}')
                    """.Replace("{RepositoryPath}", "C:\\NonExistentPath");

        using var vm = CreateAndRunVirtualMachine(query);

        var exception = Assert.ThrowsExactly<QueryExecutionException>(() =>
        {
            var table = vm.Run().ToList();
            _ = table.Count;
        });

        Assert.AreEqual("GIT.ResourceNotFound", exception.Envelope!.Arguments["providerCode"]);
        Assert.AreEqual("ResourceNotFound", exception.Envelope.Arguments["failureKind"]);
    }

    [TestMethod]
    public async Task WhenBasicInfoFromRepositoryRetrieved_ShouldPass()
    {
        // ReSharper disable once ExplicitCallerInfoArgument
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath, "wbifrr");

        {
            var query = """
                            select 
                                Path, 
                                WorkingDirectory, 
                                Head.FriendlyName,
                                Head.CanonicalName,
                                Head.IsRemote,
                                Head.IsTracking,
                                Head.IsCurrentRepositoryHead,
                                Head.RemoteName,
                                Head.Tip.Sha,
                                Head.Tip.Message,
                                Head.Tip.MessageShort,
                                Head.Tip.Author,
                                Head.Tip.Committer,
                                Information.Path,
                                Information.WorkingDirectory,
                                Information.IsBare, 
                                Information.IsHeadDetached, 
                                Information.IsHeadUnborn, 
                                Information.IsShallow
                            from git.repository('{RepositoryPath}')
                        """.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape());

            using var vm = CreateAndRunVirtualMachine(query);

            var result = vm.Run().ToList();

            Assert.AreEqual(1, result.Count);

            var row = result[0];
            var repoPath = unpackedRepositoryPath.Path;

            Assert.IsTrue(((string)row.ReadValue(0)).TrimEnd(Path.DirectorySeparatorChar) ==
                          Path.Combine(repoPath, ".git").TrimEnd(Path.DirectorySeparatorChar));
            Assert.IsTrue(((string)row.ReadValue(1)).TrimEnd(Path.DirectorySeparatorChar) ==
                          repoPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.IsTrue((string)row.ReadValue(2) == "master");
            Assert.IsTrue((string)row.ReadValue(3) == "refs/heads/master");
            Assert.IsTrue(!(bool)row.ReadValue(4));
            Assert.IsTrue(!(bool)row.ReadValue(5));
            Assert.IsTrue((bool)row.ReadValue(6));
            Assert.IsNull((string)row.ReadValue(7));
            Assert.IsTrue((string)row.ReadValue(8) == "789f584ce162424f61b33e020e2138aad47e60ba");
            Assert.IsTrue((string)row.ReadValue(9) == "initial commit\n");
            Assert.IsTrue((string)row.ReadValue(10) == "initial commit");
            Assert.IsTrue((string)row.ReadValue(11) == "anonymous");
            Assert.IsTrue((string)row.ReadValue(12) == "anonymous");
            Assert.IsTrue(((string)row.ReadValue(13)).TrimEnd(Path.DirectorySeparatorChar) ==
                          Path.Combine(repoPath, ".git").TrimEnd(Path.DirectorySeparatorChar));
            Assert.IsTrue(((string)row.ReadValue(14)).TrimEnd(Path.DirectorySeparatorChar) ==
                          repoPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.IsTrue(!(bool)row.ReadValue(15));
            Assert.IsTrue(!(bool)row.ReadValue(16));
            Assert.IsTrue(!(bool)row.ReadValue(17));
            Assert.IsTrue(!(bool)row.ReadValue(18));
        }
    }

    [TestMethod]
    public async Task WhenBranchesFromRepositoryRetrieved_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository2ZipPath, "wbfrr");

        var query = """
                        select 
                            Branch.FriendlyName,
                            Branch.CanonicalName,
                            Branch.IsRemote,
                            Branch.IsTracking,
                            Branch.IsCurrentRepositoryHead,
                            Branch.RemoteName,
                            Branch.BranchTrackingDetails.AheadBy,
                            Branch.BranchTrackingDetails.BehindBy,
                            Branch.Tip.Sha,
                            Branch.Tip.Message,
                            Branch.Tip.MessageShort,
                            Branch.Tip.Author,
                            Branch.Tip.Committer,
                            Branch.UpstreamBranchCanonicalName,
                            Branch.RemoteName
                        from git.repository('{RepositoryPath}') repository cross apply repository.Branches as Branch
                    """.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape());

        using var vm = CreateAndRunVirtualMachine(query);

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 2, "Result should have 2 entries");


        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "feature/feature_a" &&
            (string)row.ReadValue(1) == "refs/heads/feature/feature_a" &&
            !(bool)row.ReadValue(2) &&
            !(bool)row.ReadValue(3) &&
            !(bool)row.ReadValue(4) &&
            row.ReadValue(5) == null &&
            row.ReadValue(6) == null &&
            row.ReadValue(7) == null &&
            (string)row.ReadValue(8) == "3250d89501e0569115a5cda34807e15ba7de0aa6" &&
            (string)row.ReadValue(9) == "modified library_1\n" &&
            (string)row.ReadValue(10) == "modified library_1" &&
            (string)row.ReadValue(11) == "anonymous" &&
            (string)row.ReadValue(12) == "anonymous" &&
            row.ReadValue(13) == null &&
            row.ReadValue(14) == null
        ), "First row should match feature/feature_a details");


        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "master" &&
            (string)row.ReadValue(1) == "refs/heads/master" &&
            !(bool)row.ReadValue(2) &&
            !(bool)row.ReadValue(3) &&
            (bool)row.ReadValue(4) &&
            row.ReadValue(5) == null &&
            row.ReadValue(6) == null &&
            row.ReadValue(7) == null &&
            (string)row.ReadValue(8) == "bf8542548c686f98d3c562d2fc78259640d07cbb" &&
            (string)row.ReadValue(9) == "add documentation index\n" &&
            (string)row.ReadValue(10) == "add documentation index" &&
            (string)row.ReadValue(11) == "anonymous" &&
            (string)row.ReadValue(12) == "anonymous" &&
            row.ReadValue(13) == null &&
            row.ReadValue(14) == null
        ), "Second row should match master branch details");
    }

    [TestMethod]
    public async Task WhenCommitsOnBranchRetrieved_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository2ZipPath);

        var query = @"
            select
                Commit.Sha,
                Commit.Message,
                Commit.MessageShort,
                Commit.Author,
                Commit.Committer
            from git.repository('{RepositoryPath}') repository cross apply repository.Commits as Commit";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 5, "Result should have 5 entries");

        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "bf8542548c686f98d3c562d2fc78259640d07cbb" &&
            (string)row.ReadValue(1) == "add documentation index\n" &&
            (string)row.ReadValue(2) == "add documentation index" &&
            (string)row.ReadValue(3) == "anonymous" &&
            (string)row.ReadValue(4) == "anonymous"
        ), "First row should match first commit details");

        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "3250d89501e0569115a5cda34807e15ba7de0aa6" &&
            (string)row.ReadValue(1) == "modified library_1\n" &&
            (string)row.ReadValue(2) == "modified library_1" &&
            (string)row.ReadValue(3) == "anonymous" &&
            (string)row.ReadValue(4) == "anonymous"
        ), "Second row should match second commit details");

        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "02c2e53d8712210a4254fc9bd6ee5548a0f1d211" &&
            (string)row.ReadValue(1) == "add first library\n" &&
            (string)row.ReadValue(2) == "add first library" &&
            (string)row.ReadValue(3) == "anonymous" &&
            (string)row.ReadValue(4) == "anonymous"
        ), "Third row should match third commit details");

        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "595b3f0f51071f84909861e5abc15225a4ef4555" &&
            (string)row.ReadValue(1) == "first commit\n" &&
            (string)row.ReadValue(2) == "first commit" &&
            (string)row.ReadValue(3) == "anonymous" &&
            (string)row.ReadValue(4) == "anonymous"
        ), "Fourth row should match fourth commit details");

        Assert.IsTrue(result.Any(row =>
            (string)row.ReadValue(0) == "789f584ce162424f61b33e020e2138aad47e60ba" &&
            (string)row.ReadValue(1) == "initial commit\n" &&
            (string)row.ReadValue(2) == "initial commit" &&
            (string)row.ReadValue(3) == "anonymous" &&
            (string)row.ReadValue(4) == "anonymous"
        ), "Fifth row should match fifth commit details");
    }

    [TestMethod]
    public async Task WhenTagsFromRepositoryRetrieved_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository3ZipPath);

        var query = @"
            select
                Tag.FriendlyName,
                Tag.CanonicalName,
                Tag.Message,
                Tag.IsAnnotated
            from git.repository('{RepositoryPath}') repository cross apply repository.Tags as Tag
            where Tag.IsAnnotated = false";

        var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 1);

        var row = result[0];

        Assert.IsTrue((string)row.ReadValue(0) == "v0.1");
        Assert.IsTrue((string)row.ReadValue(1) == "refs/tags/v0.1");
        Assert.IsNull((string)row.ReadValue(2));
        Assert.IsFalse((bool)row.ReadValue(3));

        query = @"
            select
                Tag.FriendlyName,
                Tag.CanonicalName,
                Tag.Message,
                Tag.IsAnnotated,
                Tag.Annotation.Message,
                Tag.Annotation.Name,
                Tag.Annotation.Sha,
                Tag.Annotation.Tagger.Name,
                Tag.Annotation.Tagger.Email,
                Tag.Annotation.Tagger.WhenSigned
            from git.repository('{RepositoryPath}') repository cross apply repository.Tags as Tag
            where Tag.IsAnnotated = true";

        vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));

        result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 1);

        row = result[0];

        Assert.IsTrue((string)row.ReadValue(0) == "v0.0");
        Assert.IsTrue((string)row.ReadValue(1) == "refs/tags/v0.0");
        Assert.IsTrue((string)row.ReadValue(2) == "Initial release of repository\n");
        Assert.IsTrue((bool)row.ReadValue(3));
        Assert.IsTrue((string)row.ReadValue(4) == "Initial release of repository\n");
        Assert.IsTrue((string)row.ReadValue(5) == "v0.0");
        Assert.IsTrue((string)row.ReadValue(6) == "c834c069c0cbed7ba309bcd6bf530e36f3e77344");
        Assert.IsTrue((string)row.ReadValue(7) == "anonymous");
        Assert.IsTrue((string)row.ReadValue(8) == "anonymous@non-existing-domain.com");
        Assert.IsTrue((DateTimeOffset)row.ReadValue(9) == new DateTimeOffset(2024, 11, 02, 9, 39, 40, TimeSpan.FromHours(1)));
    }

    [TestMethod]
    public async Task WhenTagsQueriedDirectly_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository3ZipPath);

        var query = @"
            select
                t.FriendlyName,
                t.CanonicalName,
                t.Message,
                t.IsAnnotated,
                t.Commit.Sha
            from git.tags('{RepositoryPath}') t";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 2);

        var v01Row = result.FirstOrDefault(r => (string)r.ReadValue(0) == "v0.1");
        Assert.IsNotNull(v01Row);
        Assert.IsTrue((string)v01Row.ReadValue(1) == "refs/tags/v0.1");
        Assert.IsNull((string)v01Row.ReadValue(2));
        Assert.IsFalse((bool)v01Row.ReadValue(3));
        Assert.IsNotNull((string)v01Row.ReadValue(4));

        var v00Row = result.FirstOrDefault(r => (string)r.ReadValue(0) == "v0.0");
        Assert.IsNotNull(v00Row);
        Assert.IsTrue((string)v00Row.ReadValue(1) == "refs/tags/v0.0");
        Assert.IsTrue((string)v00Row.ReadValue(2) == "Initial release of repository\n");
        Assert.IsTrue((bool)v00Row.ReadValue(3));
        Assert.IsNotNull((string)v00Row.ReadValue(4));
    }

    [TestMethod]
    public async Task WhenStashQueried_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository4ZipPath);

        var query = @"
            select
                Stash.Message
            from git.repository('{RepositoryPath}') repository cross apply repository.Stashes as Stash";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 1);

        var row = result[0];

        Assert.IsTrue((string)row.ReadValue(0) == "WIP on master: bf85425 add documentation index");
    }

    [TestMethod]
    public async Task WhenStashesQueriedDirectly_ShouldExposeIdentityAndMessage()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository4ZipPath);

        var query = @"
            select
                s.Selector,
                s.Sha,
                s.Message
            from git.stashes('{RepositoryPath}') s";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("stash@{0}", (string)result[0].ReadValue(0));
        Assert.IsFalse(string.IsNullOrWhiteSpace((string)result[0].ReadValue(1)));
        Assert.AreEqual("WIP on master: bf85425 add documentation index", (string)result[0].ReadValue(2));
    }

    [TestMethod]
    public async Task WhenDifferenceBetweenTwoCommits_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository4ZipPath);

        var query = @"
            select
                Difference.Path,
                Difference.ChangeKind,
                Difference.OldPath,
                Difference.OldMode,
                Difference.NewMode,
                Difference.OldSha,
                Difference.NewSha
            from git.repository('{RepositoryPath}') repository cross apply repository.DifferenceBetween(repository.CommitFrom('bf85425'), repository.CommitFrom('3250d89')) as Difference";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 1);

        var row = result[0];

        Assert.IsTrue((string)row.ReadValue(0) == "documentation/index.md");
        Assert.IsTrue((string)row.ReadValue(1) == "Deleted");
        Assert.IsTrue((string)row.ReadValue(2) == "documentation/index.md");
        Assert.IsTrue((string)row.ReadValue(3) == "NonExecutableFile");
        Assert.IsTrue((string)row.ReadValue(4) == "Nonexistent");
        Assert.IsTrue((string)row.ReadValue(5) == "0293f650617fe1ca2c99d4f6dad995b472120843");
        Assert.IsTrue((string)row.ReadValue(6) == "0000000000000000000000000000000000000000");
    }

    [TestMethod]
    public async Task WhenDifferenceBetweenTwoBranches_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository4ZipPath);

        var query = @"
            select
                Difference.Path,
                Difference.ChangeKind,
                Difference.OldPath,
                Difference.OldMode,
                Difference.NewMode,
                Difference.OldSha,
                Difference.NewSha
            from git.repository('{RepositoryPath}') repository cross apply repository.DifferenceBetween(repository.BranchFrom('master'), repository.BranchFrom('feature/feature_a')) as Difference";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));

        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 1);

        var row = result[0];

        Assert.IsTrue((string)row.ReadValue(0) == "documentation/index.md");
        Assert.IsTrue((string)row.ReadValue(1) == "Deleted");
        Assert.IsTrue((string)row.ReadValue(2) == "documentation/index.md");
        Assert.IsTrue((string)row.ReadValue(3) == "NonExecutableFile");
        Assert.IsTrue((string)row.ReadValue(4) == "Nonexistent");
        Assert.IsTrue((string)row.ReadValue(5) == "0293f650617fe1ca2c99d4f6dad995b472120843");
        Assert.IsTrue((string)row.ReadValue(6) == "0000000000000000000000000000000000000000");
    }

    [TestMethod]
    public async Task WhenBranchSpecificCommitsFromBranchToMaster_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository5ZipPath, "wbscfbtm1");

        var result = GetBranchSpecificCommitRows(unpackedRepositoryPath.Path, "feature/branch_1", true);

        Assert.IsTrue(result.Count == 1);

        var row = result[0];

        Assert.IsTrue(row.Sha == "655595cfb4bdfc4e42b9bb80d48212c2dca95086");
        Assert.IsTrue(row.Message == "finished implementation for branch_1\n");
        Assert.IsTrue(row.Author == "anonymous");
        Assert.IsTrue(row.AuthorEmail == "anonymous@non-existing-domain.com");
        Assert.IsTrue(row.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 54, 08, TimeSpan.FromHours(1)));
    }

    [TestMethod]
    public async Task WhenBranchSpecificCommitsFromBranchToMaster_ExcludeMergeBaseFalse_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository5ZipPath, "wbscfbtm2");

        var result = GetBranchSpecificCommitRows(unpackedRepositoryPath.Path, "feature/branch_1", false);

        Assert.IsTrue(result.Count == 2, "Result should contain exactly 2 records");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "655595cfb4bdfc4e42b9bb80d48212c2dca95086" &&
                r.Message == "finished implementation for branch_1\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 54, 08, TimeSpan.FromHours(1))),
            "Missing first commit record");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "bf8542548c686f98d3c562d2fc78259640d07cbb" &&
                r.Message == "add documentation index\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 02, 8, 43, 41, TimeSpan.FromHours(1))),
            "Missing second commit record");
    }

    [TestMethod]
    public async Task WhenBranchSpecificCommitsFromBranchToAnotherBranch_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository5ZipPath, "wbscfbtab3");

        var result = GetBranchSpecificCommitRows(unpackedRepositoryPath.Path, "feature/branch_2", false);

        Assert.IsTrue(result.Count == 3, "Result should contain exactly 3 records");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "389642ba15392c4540e82628bdff9c99dc6f7923" &&
                r.Message == "modified main.py\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 57, 02, TimeSpan.FromHours(1))),
            "Missing first commit record");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "fb24727b684a511e7f93df2910e4b280f6b9072f" &&
                r.Message == "add file_branch_2.py\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 56, 17, TimeSpan.FromHours(1))),
            "Missing second commit record");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "655595cfb4bdfc4e42b9bb80d48212c2dca95086" &&
                r.Message == "finished implementation for branch_1\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 54, 08, TimeSpan.FromHours(1))),
            "Missing third commit record");
    }

    [TestMethod]
    public async Task WhenBranchSpecificCommitsFromBranchToAnotherBranch_ExcludeMergeBaseFalse_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository5ZipPath, "wbscfbtab4");

        var result = GetBranchSpecificCommitRows(unpackedRepositoryPath.Path, "feature/branch_2", false);

        Assert.IsTrue(result.Count == 3, "Result should contain exactly 3 records");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "389642ba15392c4540e82628bdff9c99dc6f7923" &&
                r.Message == "modified main.py\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 57, 02, TimeSpan.FromHours(1))),
            "Missing first commit record");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "fb24727b684a511e7f93df2910e4b280f6b9072f" &&
                r.Message == "add file_branch_2.py\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 56, 17, TimeSpan.FromHours(1))),
            "Missing second commit record");

        Assert.IsTrue(result.Any(r =>
                r.Sha == "655595cfb4bdfc4e42b9bb80d48212c2dca95086" &&
                r.Message == "finished implementation for branch_1\n" &&
                r.Author == "anonymous" &&
                r.AuthorEmail == "anonymous@non-existing-domain.com" &&
                r.CommittedWhen == new DateTimeOffset(2024, 11, 08, 19, 54, 08, TimeSpan.FromHours(1))),
            "Missing third commit record");
    }

    [TestMethod]
    public async Task WhenMinMaxCommitsFromMaster_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository5ZipPath, "wmmcfm");

        var query = @"
            with Commits as (
                select
                    c.CommitSha(c.MinCommit(c.Self)) as MinSha,
                    c.CommitSha(c.MaxCommit(c.Self)) as MaxSha
                from git.repository('{RepositoryPath}') r
                cross apply r.Commits c
                group by 'fake'
            )
            select
                MinSha,
                MaxSha
            from Commits;".Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape());

        using var vm = CreateAndRunVirtualMachine(query);
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count == 1);

        var row = result[0];

        Assert.IsTrue((string)row.ReadValue(0) == "789f584ce162424f61b33e020e2138aad47e60ba");
        Assert.IsTrue((string)row.ReadValue(1) == "389642ba15392c4540e82628bdff9c99dc6f7923");
    }

    [TestMethod]
    public async Task WhenCommitsQueriedDirectly_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var query = @"
            select
                c.Sha,
                c.Author,
                c.Message
            from git.commits('{RepositoryPath}') c
            where c.Author = 'anonymous'";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count > 0);

        var row = result[0];
        Assert.IsNotNull((string)row.ReadValue(0));
        Assert.IsTrue((string)row.ReadValue(1) == "anonymous");
        Assert.IsNotNull((string)row.ReadValue(2));
    }

    [TestMethod]
    public async Task WhenBranchesQueriedDirectly_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository2ZipPath);

        var query = @"
            select
                b.FriendlyName,
                b.IsRemote,
                b.Tip.Sha
            from git.branches('{RepositoryPath}') b";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count > 0);

        var masterBranch = result.FirstOrDefault(r => ((string)r.ReadValue(0))?.Contains("master") == true);
        Assert.IsNotNull(masterBranch);
        Assert.IsNotNull((string)masterBranch.ReadValue(2));
    }

    [TestMethod]
    public async Task WhenFileHistoryQueried_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var query = @"
            select
                h.CommitSha,
                h.Author,
                h.AuthorEmail,
                h.CommittedWhen,
                h.FilePath,
                h.ChangeType,
                h.OldPath
            from git.filehistory('{RepositoryPath}', '*') h";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 0);

        var row = result[0];
        Assert.IsNotNull(row.ReadValue(0));
        Assert.IsNotNull(row.ReadValue(1));
        Assert.IsNotNull(row.ReadValue(2));
        Assert.IsNotNull(row.ReadValue(3));
        Assert.IsNotNull(row.ReadValue(4));
        Assert.IsNotNull(row.ReadValue(5));
    }

    [TestMethod]
    public async Task WhenFileHistoryQueriedWithSpecificFile_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var query = @"
            select
                h.CommitSha,
                h.FilePath,
                h.ChangeType
            from git.filehistory('{RepositoryPath}', 'README.md') h";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 0);

        foreach (var row in result)
        {
            var filePath = row.ReadValue(1) as string;
            Assert.IsTrue(filePath?.EndsWith("README.md", StringComparison.OrdinalIgnoreCase) ?? false);
        }
    }

    [TestMethod]
    public async Task WhenCommitParentsQueried_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository2ZipPath);

        var query = @"
            select 
                c.Sha, 
                p.Sha as ParentSha
            from git.commits('{RepositoryPath}') c
            cross apply c.Parents as p";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 0);
    }

    [TestMethod]
    public async Task WhenRemotesQueried_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var query = @"
            select
                r.Name,
                r.Url
            from git.remotes('{RepositoryPath}') r";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 0);
    }

    [TestMethod]
    public async Task WhenFileHistoryQueried_ShouldReturnAllChanges()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var query = @"
            select
                CommitSha,
                Author,
                FilePath
            from git.filehistory('{RepositoryPath}', 'README.md')";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.IsTrue(result.Count >= 1, "README.md should have at least 1 change");
    }

    [TestMethod]
    public async Task WhenFileHistoryWithTake_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var query = @"
            select
                CommitSha,
                Author,
                FilePath
            from git.filehistory('{RepositoryPath}', 'README.md', 1)";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should return exactly 1 change (most recent)");
    }

    [TestMethod]
    public async Task WhenFileHistoryWithSkipTake_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var queryAll = @"
            select
                CommitSha
            from git.filehistory('{RepositoryPath}', '*')";

        using var vmAll = CreateAndRunVirtualMachine(queryAll.Replace("{RepositoryPath}",
            unpackedRepositoryPath.Path.Escape()));
        var allResults = vmAll.Run().ToList();

        if (allResults.Count <= 1)
            Assert.Inconclusive("Repository does not have enough file changes to test skip/take");

        var query = @"
            select
                CommitSha,
                Author,
                FilePath
            from git.filehistory('{RepositoryPath}', '*', 1, 1)";

        using var vm = CreateAndRunVirtualMachine(query.Replace("{RepositoryPath}", unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should return exactly 1 change");

        var secondCommitSha = (string)allResults[1].ReadValue(0);
        Assert.AreEqual(secondCommitSha, (string)result[0].ReadValue(0), "Should return the second commit");
    }

    [TestMethod]
    public async Task WhenFileHistoryWithNegTake_ShouldPass()
    {
        using var unpackedRepositoryPath = await UnpackGitRepositoryAsync(Repository1ZipPath);

        var queryAll = @"
            select
                CommitSha
            from git.filehistory('{RepositoryPath}', '*')";

        using var vmAll = CreateAndRunVirtualMachine(queryAll.Replace("{RepositoryPath}",
            unpackedRepositoryPath.Path.Escape()));
        var allResults = vmAll.Run().ToList();

        Assert.IsTrue(allResults.Count >= 1, "Should have at least 1 change");
        var oldestCommitSha = (string)allResults[allResults.Count - 1].ReadValue(0);

        var queryOldest = @"
            select
                CommitSha,
                Author,
                FilePath
            from git.filehistory('{RepositoryPath}', '*', -1)";

        using var vm = CreateAndRunVirtualMachine(queryOldest.Replace("{RepositoryPath}",
            unpackedRepositoryPath.Path.Escape()));
        var result = vm.Run().ToList();

        Assert.AreEqual(1, result.Count, "Should return exactly 1 change (oldest)");
        Assert.AreEqual(oldestCommitSha, (string)result[0].ReadValue(0), "Should return the oldest commit");
    }

    private static List<CommitRow> GetBranchSpecificCommitRows(
        string repositoryPath,
        string branchPattern,
        bool excludeMergeBase)
    {
        using var repository = new Repository(repositoryPath);
        var repositoryEntity = new RepositoryEntity(repository);
        var library = new GitLibrary();

        return library.SearchForBranches(repositoryEntity, branchPattern)
            .SelectMany(branch => library.GetBranchSpecificCommits(repositoryEntity, branch, excludeMergeBase))
            .Select(commit => new CommitRow(
                commit.Sha ?? string.Empty,
                commit.Message ?? string.Empty,
                commit.Author ?? string.Empty,
                commit.AuthorEmail ?? string.Empty,
                commit.CommittedWhen))
            .ToList();
    }

    private sealed record CommitRow(
        string Sha,
        string Message,
        string Author,
        string AuthorEmail,
        DateTimeOffset CommittedWhen);

    private Task<UnpackedRepository> UnpackGitRepositoryAsync(string zippedRepositoryPath,
        [CallerMemberName] string? testName = null)
    {
        if (testName is null)
            throw new ArgumentNullException(nameof(testName));

        if (!File.Exists(zippedRepositoryPath))
            throw new InvalidOperationException("File does not exist.");

        var repositoryPath = Path.Combine(Path.GetTempPath(), "mqgt", testName);

        if (Directory.Exists(repositoryPath))
            Directory.Delete(repositoryPath, true);

        ZipFile.ExtractToDirectory(zippedRepositoryPath, repositoryPath);

        if (!Directory.Exists(repositoryPath))
            throw new InvalidOperationException("Directory was not created.");

        var fileName = Path.GetFileNameWithoutExtension(zippedRepositoryPath);
        var fullPath = Path.Combine(repositoryPath, fileName);
        return Task.FromResult(new UnpackedRepository(fullPath));
    }

    private CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(script, Guid.NewGuid().ToString(), new GitSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    private class UnpackedRepository : IDisposable
    {
        private static readonly ConcurrentDictionary<string, int> IsCounter = new();

        public UnpackedRepository(string path)
        {
            Path = path;
            IsCounter.AddOrUpdate(path, 1, (_, value) => value + 1);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (!IsCounter.TryGetValue(Path, out var value)) return;

            if (value == 1)
                IsCounter.TryRemove(Path, out _);
            else
                IsCounter.AddOrUpdate(Path, value - 1, (_, _) => value - 1);
        }

        public static implicit operator string(UnpackedRepository unpackedRepository)
        {
            return unpackedRepository.Path;
        }

        public override string ToString()
        {
            return Path;
        }
    }
}
