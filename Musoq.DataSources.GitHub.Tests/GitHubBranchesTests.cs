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

namespace Musoq.DataSources.GitHub.Tests;

[TestClass]
public class GitHubBranchesTests
{
    static GitHubBranchesTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenBranchesQueried_ShouldReturnValues()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetBranchesAsync("testowner", "testrepo", It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<BranchEntity>
            {
                MockEntityFactory.CreateBranch("main", "abc123", true, "testowner", "testrepo"),
                MockEntityFactory.CreateBranch("develop", "def456", false, "testowner", "testrepo"),
                MockEntityFactory.CreateBranch("feature-branch", "ghi789", false, "testowner", "testrepo")
            });

        var query =
            "select Name, CommitSha, Protected, RepositoryOwner, RepositoryName from github.branches('testowner', 'testrepo')";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(3, table.Count);

        // Check first row - note: order may not be guaranteed, so we check existence
        var names = new List<string> { (string)table[0].ReadValue(0), (string)table[1].ReadValue(0), (string)table[2].ReadValue(0) };
        Assert.IsTrue(names.Contains("main"), "Expected 'main' branch");
        Assert.IsTrue(names.Contains("develop"), "Expected 'develop' branch");
        Assert.IsTrue(names.Contains("feature-branch"), "Expected 'feature-branch' branch");


        var mainRow = table.FirstOrDefault(r => (string)r.ReadValue(0) == "main");
        Assert.IsNotNull(mainRow, "Main branch should exist");
        Assert.AreEqual("abc123", mainRow?.ReadValue(1));
        Assert.AreEqual(true, mainRow?.ReadValue(2));
        Assert.AreEqual("testowner", mainRow?.ReadValue(3));
        Assert.AreEqual("testrepo", mainRow?.ReadValue(4));

        api.Verify(f => f.GetBranchesAsync("testowner", "testrepo", It.IsAny<int?>(), It.IsAny<int?>()), Times.Once);
    }

    [TestMethod]
    public void WhenBranchesFilteredByProtected_ShouldReturnProtectedOnly()
    {
        var api = new Mock<IGitHubApi>();

        api.Setup(f => f.GetBranchesAsync("testowner", "testrepo", It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<BranchEntity>
            {
                MockEntityFactory.CreateBranch("main", "abc123", true, "testowner", "testrepo"),
                MockEntityFactory.CreateBranch("develop", "def456", true, "testowner", "testrepo"),
                MockEntityFactory.CreateBranch("feature", "ghi789", false, "testowner", "testrepo")
            });

        var query = "select Name from github.branches('testowner', 'testrepo') where Protected = true";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(2, table.Count);

        Assert.IsTrue(table.Any(row => (string)row.ReadValue(0) == "main"));
        Assert.IsTrue(table.Any(row => (string)row.ReadValue(0) == "develop"));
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
