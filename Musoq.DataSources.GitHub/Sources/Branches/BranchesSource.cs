using Microsoft.Extensions.Logging;
using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.GitHub.Entities;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.GitHub.Sources.Branches;

internal class BranchesSource : AsyncRowsSourceBase<BranchEntity>
{
    private const string SourceName = "github_branches";
    private readonly IGitHubApi _api;
    private readonly SourceExecutionContext _executionContext;
    private readonly string _owner;
    private readonly string _repo;

    public BranchesSource(IGitHubApi api, SourceExecutionContext executionContext, string owner, string repo)
        : base(executionContext.EndWorkToken)
    {
        _api = api;
        _executionContext = executionContext;
        _owner = owner;
        _repo = repo;
    }

    protected override async Task CollectChunksAsync(IChunkWriter<BranchEntity> writer, CancellationToken cancellationToken)
    {
        if (PatternSourcePlan.HasPatterns(_executionContext))
        {
            var filtered = GitHubPatternApi.Read(_executionContext, _api, "branches", inner => new BranchesSource(_api, inner, _owner, _repo));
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
            long skipped = 0, emitted = 0;
            var plan = _executionContext.Plan;

            if (_executionContext.Plan.AcceptedTake == 0) return;
            while (!cancellationToken.IsCancellationRequested)
            {
                var branches = await api.GetBranchesAsync(_owner, _repo, perPage, page);

                if (PatternPage.RawCount(branches) == 0)
                    break;

                var planned = GitHubSourcePlanner.ApplyAcceptedPlan(branches, plan, ref skipped, ref emitted);
                if (planned.Count > 0) await WriteChunkAsync(writer, planned).ConfigureAwait(false);
                totalRowsProcessed += planned.Count;
                _executionContext.ReportDataSourceRowsRead(SourceName, totalRowsProcessed);

                if (PatternPage.RawCount(branches) < perPage || GitHubSourcePlanner.IsTakeSatisfied(plan, emitted))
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
