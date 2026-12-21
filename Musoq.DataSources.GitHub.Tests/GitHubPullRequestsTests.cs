using System;
using System.Collections.Generic;
using System.Linq;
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
public class GitHubPullRequestsTests
{
    static GitHubPullRequestsTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenPullRequestsQueried_ShouldReturnValues()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetPullRequestsAsync("testowner", "testrepo", It.IsAny<PullRequestRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()))
            .ReturnsAsync(new List<PullRequestEntity>
            {
                MockEntityFactory.CreatePullRequest(1, 201, "Add new feature", state: "open"),
                MockEntityFactory.CreatePullRequest(2, 202, "Fix bug", state: "closed", merged: true)
            });

        var query = "select Id, Number, Title, State, Merged from github.pullrequests('testowner', 'testrepo')";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);


        Assert.IsTrue(table.Any(row => (long)row.ReadValue(0) == 1L && (int)row.ReadValue(1) == 201));
        Assert.IsTrue(table.Any(row => (long)row.ReadValue(0) == 2L && (int)row.ReadValue(1) == 202));

        var pr1 = table.First(row => (long)row.ReadValue(0) == 1L);
        Assert.AreEqual(201, pr1.ReadValue(1));
        Assert.AreEqual("Add new feature", pr1.ReadValue(2));
        Assert.AreEqual("open", pr1.ReadValue(3));
        Assert.AreEqual(false, pr1.ReadValue(4));

        var pr2 = table.First(row => (long)row.ReadValue(0) == 2L);
        Assert.AreEqual(202, pr2.ReadValue(1));
        Assert.AreEqual(true, pr2.ReadValue(4));

        api.Verify(
            f => f.GetPullRequestsAsync("testowner", "testrepo", It.IsAny<PullRequestRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()), Times.Once);
    }

    [TestMethod]
    public void WhenPullRequestsFilteredByState_ShouldReturnFilteredResults()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetPullRequestsAsync("testowner", "testrepo", It.IsAny<PullRequestRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()))
            .ReturnsAsync(new List<PullRequestEntity>
            {
                MockEntityFactory.CreatePullRequest(1, 201, "Open PR", state: "open"),
                MockEntityFactory.CreatePullRequest(2, 202, "Closed PR", state: "closed")
            });

        var query = "select Number, Title from github.pullrequests('testowner', 'testrepo') where State = 'open'";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(201, table[0].ReadValue(0));
    }

    [TestMethod]
    public void WhenPullRequestsFilteredByMerged_ShouldReturnMergedOnly()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetPullRequestsAsync("testowner", "testrepo", It.IsAny<PullRequestRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()))
            .ReturnsAsync(new List<PullRequestEntity>
            {
                MockEntityFactory.CreatePullRequest(1, 201, "Merged PR", state: "closed", merged: true),
                MockEntityFactory.CreatePullRequest(2, 202, "Closed but not merged", state: "closed", merged: false)
            });

        var query =
            "select Number, Title, Merged from github.pullrequests('testowner', 'testrepo') where Merged = true";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(201, table[0].ReadValue(0));
        Assert.AreEqual(true, table[0].ReadValue(2));
    }

    [TestMethod]
    public void WhenPullRequestsFilteredByHeadRef_ShouldPassHeadToRequest()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetPullRequestsAsync("testowner", "testrepo", It.IsAny<PullRequestRequest>(), It.IsAny<int?>(),
                It.IsAny<int?>()))
            .ReturnsAsync(new List<PullRequestEntity>
            {
                MockEntityFactory.CreatePullRequest(1, 201, "Feature PR", headRef: "feature"),
                MockEntityFactory.CreatePullRequest(2, 202, "Other PR", headRef: "other")
            });

        var query = "select Number, HeadRef from github.pullrequests('testowner', 'testrepo') where HeadRef = 'feature'";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);
        Assert.AreEqual(201, table[0].ReadValue(0));

        api.Verify(
            f => f.GetPullRequestsAsync(
                "testowner",
                "testrepo",
                It.Is<PullRequestRequest>(r => r.Head == "feature"),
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
