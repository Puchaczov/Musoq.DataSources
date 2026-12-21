using System.Threading;
using System.Linq;
using System;
using System.Net;
using System.Threading.Tasks;
using Musoq.DataSources.Docker.Containers;
using Docker.DotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime.Exceptions;
using Musoq.Abstractions.Diagnostics;
using Musoq.Schema;

namespace Musoq.DataSources.Docker.Tests;

[TestClass]
public sealed class DockerDiagnosticTests
{
    [DataTestMethod]
    [DataRow("containers")]
    [DataRow("images")]
    [DataRow("networks")]
    [DataRow("volumes")]
    public void DeferredSdkFailure_ReportsEverySourceWithoutResponseBody(string source)
    {
        var cause = new DockerApiException(HttpStatusCode.ServiceUnavailable, "PRIVATE-DOCKER-BODY");
        var api = new Mock<IDockerApi>(MockBehavior.Strict);
        api.Setup(x => x.ListContainersAsync(It.IsAny<CancellationToken>())).ThrowsAsync(cause);
        api.Setup(x => x.ListImagesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(cause);
        api.Setup(x => x.ListNetworksAsync(It.IsAny<CancellationToken>())).ThrowsAsync(cause);
        api.Setup(x => x.ListVolumesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(cause);
        using var compiled = InstanceCreatorHelpers.CompileForExecution($"select * from docker.{source}() d",
            Guid.NewGuid().ToString("N"), new Provider(api.Object), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
        var error = Assert.ThrowsException<QueryExecutionException>(() => _ = compiled.Run().Count());
        Assert.AreEqual(DiagnosticCode.MQ7020_ReportedDataSourceFailure, error.Envelope!.Code);
        Assert.AreEqual("DOCKER.Unavailable", error.Envelope.Arguments["providerCode"]);
        Assert.AreEqual("true", error.Envelope.Arguments["canRetry"]);
        Assert.IsFalse(MusoqErrorEnvelopeFormatter.FormatJson(error.Envelope).Contains("PRIVATE-DOCKER-BODY", StringComparison.Ordinal));
    }

    [TestMethod, Timeout(10000)]
    public async Task CancellingAsyncReader_InterruptsOutstandingDaemonRequest()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        var api = new Mock<IDockerApi>(MockBehavior.Strict);
        api.Setup(x => x.ListContainersAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { stopped = true; }
                return Array.Empty<global::Docker.DotNet.Models.ContainerListResponse>();
            });
        var source = new ContainersSource(api.Object, RuntimeV2TestContexts.CreateExecutionContext());
        using var cancel = new CancellationTokenSource();
        await using var reader = source.ChunksAsync.GetAsyncEnumerator(cancel.Token);
        var read = reader.MoveNextAsync().AsTask();
        await started.Task;
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => read);
        Assert.IsTrue(stopped);
    }

    private sealed class Provider(IDockerApi api) : ISchemaProvider
    {
        public ISchema GetSchema(string _) => new DockerSchema(api);
    }
}
