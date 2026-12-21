using Microsoft.Extensions.Logging;
using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.GitHub.Entities;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using Octokit;

namespace Musoq.DataSources.GitHub.Sources.Repositories;

internal class RepositoriesSource : AsyncRowsSourceBase<RepositoryEntity>
{
    private const string SourceName = "github_repositories";
    private readonly IGitHubApi _api;
    private readonly SourceExecutionContext _executionContext;
    private readonly string? _owner;

    public RepositoriesSource(IGitHubApi api, SourceExecutionContext executionContext, string? owner = null)
        : base(executionContext.EndWorkToken)
    {
        _api = api;
        _executionContext = executionContext;
        _owner = owner;
    }

    protected override async Task CollectChunksAsync(
        IChunkWriter<RepositoryEntity> writer,
        CancellationToken cancellationToken)
    {
        if (PatternSourcePlan.HasPatterns(_executionContext))
        {
            var filtered = PatternSourcePlan.Read(_executionContext, inner => new RepositoriesSource(_api, inner, _owner));
            foreach (var chunk in filtered.Chunks)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            }
            return;
        }

        var api = GitHubPatternApi.Bind(_api, _executionContext, cancellationToken);
        _executionContext.ReportDataSourceBegin(SourceName);
        long totalRowsProcessed = 0;

        try
        {
            var page = 1;
            var perPage = 100;
            var plan = _executionContext.Plan;
            var filters = GitHubSourcePlanner.GetFilters(plan);
            long skipped = 0;
            long emitted = 0;

            if (_executionContext.Plan.AcceptedTake == 0) return;
            while (!cancellationToken.IsCancellationRequested)
            {
                IReadOnlyList<RepositoryEntity> repos;

                if (!string.IsNullOrEmpty(_owner))
                {
                    repos = await api.GetRepositoriesForOwnerAsync(_owner, perPage, page);
                }
                else
                {
                    var request = new RepositoryRequest();
                    GitHubSourcePlanner.ApplyRepositoryFilters(request, filters);
                    repos = await api.GetUserRepositoriesAsync(request, perPage, page);
                }

                if (PatternPage.RawCount(repos) == 0)
                    break;

                var plannedRepositories =
                    GitHubSourcePlanner.ApplyAcceptedPlan(repos, plan, ref skipped, ref emitted);

                if (plannedRepositories.Count > 0)
                {
                    await WriteChunkAsync(writer, plannedRepositories).ConfigureAwait(false);

                    totalRowsProcessed += plannedRepositories.Count;
                    _executionContext.ReportDataSourceRowsRead(SourceName, totalRowsProcessed);
                }

                if (PatternPage.RawCount(repos) < perPage || GitHubSourcePlanner.IsTakeSatisfied(plan, emitted))
                    break;

                page++;
            }
        }
        catch (Exception ex)
        {
            _executionContext.Logger.LogError(ex, "Error occurred while collecting {SourceName} data.", SourceName);
            throw;
        }
        finally
        {
            _executionContext.ReportDataSourceEnd(SourceName, totalRowsProcessed);
        }
    }
}
