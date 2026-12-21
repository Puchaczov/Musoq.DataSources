using System.Linq;
using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.DataSources.GitHub.Entities;
using Musoq.DataSources.GitHub.Tests.TestHelpers;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;
using Musoq.Schema;
using Octokit;

namespace Musoq.DataSources.GitHub.Tests;

[TestClass]
public class GitHubCommitsTests
{
    static GitHubCommitsTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenCommitsQueried_ShouldReturnValues()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f =>
                f.GetCommitsAsync("testowner", "testrepo", It.IsAny<CommitRequest>(), It.IsAny<int?>(),
                    It.IsAny<int?>()))
            .ReturnsAsync(new List<CommitEntity>
            {
                MockEntityFactory.CreateCommit("abc123def456", "Initial commit", "Test User", "test@test.com"),
                MockEntityFactory.CreateCommit("def456abc789", "Add feature", "Test User", "test@test.com")
            });

        var query =
            "select Sha, ShortSha, Message, AuthorName, AuthorEmail from github.commits('testowner', 'testrepo') order by Sha";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);
        Assert.AreEqual("abc123def456", table[0].ReadValue(0));
        Assert.AreEqual("abc123d", table[0].ReadValue(1));
        Assert.AreEqual("Initial commit", table[0].ReadValue(2));
        Assert.AreEqual("Test User", table[0].ReadValue(3));
        Assert.AreEqual("test@test.com", table[0].ReadValue(4));

        api.Verify(
            f => f.GetCommitsAsync("testowner", "testrepo", It.IsAny<CommitRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()), Times.Once);
    }

    [TestMethod]
    public void WhenCommitsForBranchQueried_ShouldPassShaParameter()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f =>
                f.GetCommitsAsync("testowner", "testrepo", It.IsAny<CommitRequest>(), It.IsAny<int?>(),
                    It.IsAny<int?>()))
            .ReturnsAsync(new List<CommitEntity>
            {
                MockEntityFactory.CreateCommit("abc123def456", "Commit on branch", "Test User", "test@test.com")
            });

        var query = "select Sha, Message from github.commits('testowner', 'testrepo', 'feature-branch')";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("abc123def456", table[0].ReadValue(0));


        api.Verify(f => f.GetCommitsAsync(
                "testowner", "testrepo",
                It.Is<CommitRequest>(r => r.Sha == "feature-branch"),
                It.IsAny<int?>(), It.IsAny<int?>()),
            Times.Once);
    }

    [TestMethod]
    public void WhenCommitsForMainBranchQueried_ShouldPassBranchNameToApi()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f =>
                f.GetCommitsAsync("testowner", "testrepo", It.IsAny<CommitRequest>(), It.IsAny<int?>(),
                    It.IsAny<int?>()))
            .ReturnsAsync(new List<CommitEntity>
            {
                MockEntityFactory.CreateCommit("abc123def456", "Commit on main", "Test User", "test@test.com"),
                MockEntityFactory.CreateCommit("def456abc789", "Another on main", "Test User", "test@test.com")
            });

        var query = "select c.Sha, c.Message from github.commits('testowner', 'testrepo', 'main') c";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);


        api.Verify(f => f.GetCommitsAsync(
                "testowner", "testrepo",
                It.Is<CommitRequest>(r => r.Sha == "main"),
                It.IsAny<int?>(), It.IsAny<int?>()),
            Times.Once);
    }

    [TestMethod]
    public void WhenBranchSpecificCommitsQueried_ShouldReturnOnlyCommitsUniqueToHeadBranch()
    {
        var api = new Mock<IGitHubApi>();


        api.Setup(f => f.GetBranchSpecificCommitsAsync("testowner", "testrepo", "main", "feature/my-feature"))
            .ReturnsAsync(new List<CommitEntity>
            {
                MockEntityFactory.CreateCommit("feat001def456", "Add feature part 1", "Dev User", "dev@test.com"),
                MockEntityFactory.CreateCommit("feat002abc789", "Add feature part 2", "Dev User", "dev@test.com")
            });

        var query =
            "select c.Sha, c.Message, c.AuthorName from github.branchcommits('testowner', 'testrepo', 'main', 'feature/my-feature') c order by c.Sha";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);
        Assert.AreEqual("feat001def456", (string)table[0].ReadValue(0));
        Assert.AreEqual("Add feature part 1", (string)table[0].ReadValue(1));
        Assert.AreEqual("feat002abc789", (string)table[1].ReadValue(0));
        Assert.AreEqual("Add feature part 2", (string)table[1].ReadValue(1));

        api.Verify(f => f.GetBranchSpecificCommitsAsync("testowner", "testrepo", "main", "feature/my-feature"),
            Times.Once);

        api.Verify(
            f => f.GetCommitsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CommitRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()), Times.Never);
    }

    [TestMethod]
    public void WhenBranchSpecificCommitsQueried_WithNoUniqueCommits_ShouldReturnEmpty()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetBranchSpecificCommitsAsync("testowner", "testrepo", "main", "feature/empty"))
            .ReturnsAsync(new List<CommitEntity>());

        var query = "select c.Sha from github.branchcommits('testowner', 'testrepo', 'main', 'feature/empty') c";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(0, table.Count);
    }

    [TestMethod]
    public void WhenCommitsFilteredByAuthorLogin_ShouldPassAuthorToRequest()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f =>
                f.GetCommitsAsync("testowner", "testrepo", It.IsAny<CommitRequest>(), It.IsAny<int?>(),
                    It.IsAny<int?>()))
            .ReturnsAsync(new List<CommitEntity>
            {
                MockEntityFactory.CreateCommit("abc123def456", "Commit by user1", authorLogin: "user1"),
                MockEntityFactory.CreateCommit("def456abc789", "Commit by user2", authorLogin: "user2")
            });

        var query =
            "select Sha, AuthorLogin from github.commits('testowner', 'testrepo') where AuthorLogin = 'user1'";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual("user1", table[0].ReadValue(1));

        api.Verify(
            f => f.GetCommitsAsync(
                "testowner",
                "testrepo",
                It.Is<CommitRequest>(r => r.Author == "user1"),
                It.IsAny<int?>(),
                It.IsAny<int?>()),
            Times.Once);
    }

    private static CompiledQuery CreateAndRunVirtualMachineWithResponse(string script, IGitHubApi api)
    {
        var mockSchemaProvider = new Mock<ISchemaProvider>();

        mockSchemaProvider.Setup(f => f.GetSchema(It.IsAny<string>())).Returns(
            new GitHubSchema(api));

        return InstanceCreatorHelpers.CompileForExecution(
            script,
            Guid.NewGuid().ToString(),
            mockSchemaProvider.Object,
            new Dictionary<uint, IReadOnlyDictionary<string, string>>
            {
                {
                    0, new Dictionary<string, string>
                    {
                        { "GITHUB_TOKEN", "test_token" }
                    }
                }
            });
    }
}
