using System.Threading;
using System.Linq;
using System;
using System.Collections.Generic;
using Docker.DotNet.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Runtime;
using Musoq.Schema;

namespace Musoq.DataSources.Docker.Tests;

[TestClass]
public class DockerTests
{
    static DockerTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void WhenContainersQueried_ShouldReturnValues()
    {
        var api = new Mock<IDockerApi>();

        api.Setup(f => f.ListContainersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ContainerListResponse>
            {
                new()
                {
                    ID = "1",
                    Names = new List<string> { "1" },
                    Image = "1",
                    ImageID = "1",
                    Command = "1",
                    Created = DateTime.MinValue,
                    State = "1",
                    Status = "1",
                    Ports = new List<Port> { new() { IP = "1", PrivatePort = 1, PublicPort = 1, Type = "1" } },
                    Labels = new Dictionary<string, string> { { "1", "1" } },
                    SizeRw = 1,
                    SizeRootFs = 1,
                    NetworkSettings = new SummaryNetworkSettings
                    {
                        Networks = new Dictionary<string, EndpointSettings>
                        {
                            { "1", new EndpointSettings { IPAddress = "1", MacAddress = "1" } }
                        }
                    },
                    Mounts = new List<MountPoint>
                    {
                        new()
                        {
                            Destination = "1", Driver = "1", Mode = "1", Name = "1", RW = true, Source = "1", Type = "1"
                        }
                    }
                }
            });

        var query =
            "select ID, Image, ImageID, Command, Created, State, Status, SizeRw, SizeRootFs, NetworkSettings, FlattenPorts from docker.containers()";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual("1", table[0].ReadValue(0));

        Assert.AreEqual("1", table[0].ReadValue(1));
        Assert.AreEqual("1", table[0].ReadValue(2));
        Assert.AreEqual("1", table[0].ReadValue(3));
        Assert.AreEqual(DateTime.MinValue, table[0].ReadValue(4));
        Assert.AreEqual("1", table[0].ReadValue(5));
        Assert.AreEqual("1", table[0].ReadValue(6));
        Assert.AreEqual(1L, table[0].ReadValue(7));
        Assert.AreEqual(1L, table[0].ReadValue(8));

        var networkSettings = (string)table[0].ReadValue(9);

        Assert.IsTrue(networkSettings.Contains("1:1:1"));

        Assert.AreEqual("1:1", table[0].ReadValue(10));

        var names = RunQuery("select n.Value from docker.containers() c cross apply c.Names n", api.Object);
        Assert.AreEqual(1, names.Count);
        Assert.AreEqual("1", names[0].ReadValue(0));

        var ports = RunQuery("select p.Value from docker.containers() c cross apply c.Ports p", api.Object);
        Assert.AreEqual(1, ports.Count);
        Assert.AreEqual("1:1", ports[0].ReadValue(0));

        var labels = RunQuery("select l.Key, l.Value from docker.containers() c cross apply c.Labels l", api.Object);
        Assert.AreEqual(1, labels.Count);
        Assert.AreEqual("1", labels[0].ReadValue(0));
        Assert.AreEqual("1", labels[0].ReadValue(1));

        var mounts = RunQuery("select m.Value from docker.containers() c cross apply c.Mounts m", api.Object);
        Assert.AreEqual(1, mounts.Count);
        Assert.AreEqual("1:1:1:1:1:1:True", mounts[0].ReadValue(0));

        api.Verify(f => f.ListContainersAsync(It.IsAny<CancellationToken>()), Times.Exactly(5));
    }

    [TestMethod]
    public void WhenImagesQueried_ShouldReturnValues()
    {
        var api = new Mock<IDockerApi>();

        api.Setup(f => f.ListImagesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ImagesListResponse>
            {
                new()
                {
                    Created = DateTime.MinValue,
                    ID = "1",
                    ParentID = "1",
                    RepoDigests = new List<string> { "1" },
                    RepoTags = new List<string> { "1" },
                    SharedSize = 1,
                    Size = 1,
                    VirtualSize = 1
                }
            });

        var query =
            "select Created, ID, ParentID, SharedSize, Size, VirtualSize from docker.images()";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(DateTime.MinValue, table[0].ReadValue(0));
        Assert.AreEqual("1", table[0].ReadValue(1));

        Assert.AreEqual(1L, table[0].ReadValue(3));
        Assert.AreEqual(1L, table[0].ReadValue(4));
        Assert.AreEqual(1L, table[0].ReadValue(5));

        var repoDigests = RunQuery("select d.Value from docker.images() i cross apply i.RepoDigests d", api.Object);
        Assert.AreEqual(1, repoDigests.Count);
        Assert.AreEqual("1", repoDigests[0].ReadValue(0));

        var repoTags = RunQuery("select t.Value from docker.images() i cross apply i.RepoTags t", api.Object);
        Assert.AreEqual(1, repoTags.Count);
        Assert.AreEqual("1", repoTags[0].ReadValue(0));

        api.Verify(f => f.ListImagesAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [TestMethod]
    public void WhenVolumesQueried_ShouldReturnValues()
    {
        var api = new Mock<IDockerApi>();

        api.Setup(f => f.ListVolumesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<VolumeResponse>
            {
                new()
                {
                    CreatedAt = "now",
                    Driver = "1",
                    Labels = new Dictionary<string, string> { { "1", "1" } },
                    Mountpoint = "1",
                    Name = "1",
                    Options = new Dictionary<string, string> { { "1", "1" } },
                    Scope = "1"
                }
            });

        var query = "select CreatedAt, Driver, Mountpoint, Name, Scope from docker.volumes()";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual("now", table[0].ReadValue(0));
        Assert.AreEqual("1", table[0].ReadValue(1));

        Assert.AreEqual("1", table[0].ReadValue(2));
        Assert.AreEqual("1", table[0].ReadValue(3));
        Assert.AreEqual("1", table[0].ReadValue(4));

        var labels = RunQuery("select l.Key, l.Value from docker.volumes() v cross apply v.Labels l", api.Object);
        Assert.AreEqual(1, labels.Count);
        Assert.AreEqual("1", labels[0].ReadValue(0));
        Assert.AreEqual("1", labels[0].ReadValue(1));

        var options = RunQuery("select o.Key, o.Value from docker.volumes() v cross apply v.Options o", api.Object);
        Assert.AreEqual(1, options.Count);
        Assert.AreEqual("1", options[0].ReadValue(0));
        Assert.AreEqual("1", options[0].ReadValue(1));

        api.Verify(f => f.ListVolumesAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [TestMethod]
    public void WhenNetworksQueries_ShouldReturnValues()
    {
        var api = new Mock<IDockerApi>();

        api.Setup(f => f.ListNetworksAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<NetworkResponse>
            {
                new()
                {
                    Created = DateTime.MinValue,
                    Driver = "1",
                    EnableIPv6 = true,
                    ID = "1",
                    Internal = true,
                    Labels = new Dictionary<string, string> { { "1", "1" } },
                    Name = "1",
                    Options = new Dictionary<string, string> { { "1", "1" } },
                    Scope = "1"
                }
            });

        var query =
            "select Created, Driver, EnableIPv6, ID, Internal, Name, Scope from docker.networks()";

        using var vm = CreateAndRunVirtualMachineWithResponse(query, api.Object);

        var table = vm.Run().ToList();

        Assert.AreEqual(1, table.Count);

        Assert.AreEqual(DateTime.MinValue, table[0].ReadValue(0));
        Assert.AreEqual("1", table[0].ReadValue(1));
        Assert.AreEqual(true, table[0].ReadValue(2));
        Assert.AreEqual("1", table[0].ReadValue(3));
        Assert.AreEqual(true, table[0].ReadValue(4));

        Assert.AreEqual("1", table[0].ReadValue(5));
        Assert.AreEqual("1", table[0].ReadValue(6));

        var labels = RunQuery("select l.Key, l.Value from docker.networks() n cross apply n.Labels l", api.Object);
        Assert.AreEqual(1, labels.Count);
        Assert.AreEqual("1", labels[0].ReadValue(0));
        Assert.AreEqual("1", labels[0].ReadValue(1));

        var options = RunQuery("select o.Key, o.Value from docker.networks() n cross apply n.Options o", api.Object);
        Assert.AreEqual(1, options.Count);
        Assert.AreEqual("1", options[0].ReadValue(0));
        Assert.AreEqual("1", options[0].ReadValue(1));

        api.Verify(f => f.ListNetworksAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    private static CompiledQuery CreateAndRunVirtualMachineWithResponse(string script, IDockerApi api)
    {
        var mockSchemaProvider = new Mock<ISchemaProvider>();

        mockSchemaProvider.Setup(f => f.GetSchema(It.IsAny<string>())).Returns(
            new DockerSchema(api));

        return InstanceCreatorHelpers.CompileForExecution(
            script,
            Guid.NewGuid().ToString(),
            mockSchemaProvider.Object,
            new Dictionary<uint, IReadOnlyDictionary<string, string>>
            {
                {
                    0, new Dictionary<string, string>
                    {
                        { "MUSOQ_AIRTABLE_API_KEY", "NOPE" },
                        { "MUSOQ_AIRTABLE_BASE_ID", "NOPE x2" }
                    }
                }
            });
    }

    private static System.Collections.Generic.List<Musoq.Schema.IReadOnlyRow> RunQuery(string script, IDockerApi api)
    {
        using var query = CreateAndRunVirtualMachineWithResponse(script, api);
        return query.Run().ToList();
    }
}
