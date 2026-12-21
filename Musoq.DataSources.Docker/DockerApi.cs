using Docker.DotNet;
using Docker.DotNet.Models;

namespace Musoq.DataSources.Docker;

internal class DockerApi : IDockerApi
{
    private readonly DockerClient _client;

    public DockerApi(DockerClient client)
    {
        _client = client;
    }

    public Task<IList<ContainerListResponse>> ListContainersAsync(CancellationToken cancellationToken)
    {
        return _client.Containers.ListContainersAsync(new ContainersListParameters(), cancellationToken);
    }

    public Task<IList<ImagesListResponse>> ListImagesAsync(CancellationToken cancellationToken)
    {
        return _client.Images.ListImagesAsync(new ImagesListParameters(), cancellationToken);
    }

    public Task<IList<NetworkResponse>> ListNetworksAsync(CancellationToken cancellationToken)
    {
        return _client.Networks.ListNetworksAsync(new NetworksListParameters(), cancellationToken);
    }

    public async Task<IList<VolumeResponse>> ListVolumesAsync(CancellationToken cancellationToken)
    {
        var volumes = await _client.Volumes.ListAsync(cancellationToken: cancellationToken);

        return volumes.Volumes;
    }
}