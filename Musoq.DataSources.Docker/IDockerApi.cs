using Docker.DotNet.Models;

namespace Musoq.DataSources.Docker;

internal interface IDockerApi
{
    Task<IList<ContainerListResponse>> ListContainersAsync(CancellationToken cancellationToken);

    Task<IList<ImagesListResponse>> ListImagesAsync(CancellationToken cancellationToken);

    Task<IList<NetworkResponse>> ListNetworksAsync(CancellationToken cancellationToken);

    Task<IList<VolumeResponse>> ListVolumesAsync(CancellationToken cancellationToken);
}