using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Os.Directories;

internal class DirectoriesSource : AsyncRowsSourceBase<DirectoryInfo>
{
    private const string DirectoriesSourceName = "directories";
    private const int ChunkSize = 2000;
    private readonly SourcePredicateExpression? _acceptedPredicate;
    private readonly OsDirectoryFilterParameters _directoryFilters;
    private readonly SourceExecutionContext _executionContext;
    private readonly string _path;
    private readonly bool _recursive;

    public DirectoriesSource(string path, bool recursive, SourceExecutionContext executionContext)
        : base(executionContext.EndWorkToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(executionContext);

        _path = new DirectoryInfo(path).FullName;
        _recursive = recursive;
        _executionContext = executionContext;
        _acceptedPredicate = executionContext.Plan.AcceptedPredicate;
        _directoryFilters = OsSourcePlanner.GetDirectoryFilters(executionContext.Plan);
    }

    protected override async Task CollectChunksAsync(
        IChunkWriter<DirectoryInfo> writer,
        CancellationToken cancellationToken)
    {
        var progress = new DataSourceProgressReporter(_executionContext, DirectoriesSourceName);
        progress.Begin();
        long totalRowsProcessed = 0;

        try
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            if (!Directory.Exists(_path))
            {
                _executionContext.ReportWarning(ProviderDiagnostics.AsWarning(
                    OsSchema.Reports.Failure(Musoq.Schema.Diagnostics.DataSourceFailureKind.Unavailable).Report,
                    "The existing empty-result fallback was used because the input directory was unavailable."));
                return;
            }

            var chunk = new List<DirectoryInfo>(ChunkSize);

            await foreach (var dir in EnumerateDirectoriesAsync(
                               _path,
                               _recursive,
                               _recursive ? null : _directoryFilters.Name,
                               cancellationToken))
            {
                progress.RowRead();

                if (_directoryFilters.Name is not null &&
                    !string.Equals(
                        Path.GetFileName(dir),
                        _directoryFilters.Name,
                        StringComparison.Ordinal))
                    continue;

                var native = NativePatternExecution.Get(_executionContext);
                if (native?.Matches(dir, OsNativePatterns.Directories) == false) continue;
                var directoryInfo = new DirectoryInfo(dir);

                if (!OsSourcePlanner.MatchesDirectoryPredicate(_acceptedPredicate, directoryInfo))
                    continue;

                native?.Constructed();
                chunk.Add(directoryInfo);

                if (chunk.Count < ChunkSize)
                    continue;

                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
                totalRowsProcessed += chunk.Count;
                chunk = [];
            }

            if (chunk.Count > 0)
            {
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
                totalRowsProcessed += chunk.Count;
            }
        }
        finally
        {
            progress.End(totalRowsProcessed);
        }
    }

    private async IAsyncEnumerable<string> EnumerateDirectoriesAsync(
        string rootPath,
        bool recursive,
        string? nameSearchPattern,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pendingDirs = new Queue<string>();
        pendingDirs.Enqueue(rootPath);

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = pendingDirs.Dequeue();
            IEnumerator<string> subDirs;

            try
            {
                subDirs = GetDirectories(currentDir, recursive, nameSearchPattern).GetEnumerator();
            }
            catch (Exception ex) when (ExpectedDirectoryException(ex))
            {
                OsSchema.Reports.Warn(_executionContext, ex, "An inaccessible directory was skipped.", cancellationToken);
                continue;
            }

            var enumerationFailed = false;
            using (subDirs)
            {
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = subDirs.MoveNext();
                    }
                    catch (Exception ex) when (ExpectedDirectoryException(ex))
                    {
                        OsSchema.Reports.Warn(_executionContext, ex, "An inaccessible directory was skipped.", cancellationToken);
                        enumerationFailed = true;
                        break;
                    }

                    if (!hasNext)
                        break;

                    cancellationToken.ThrowIfCancellationRequested();
                    var dir = subDirs.Current;
                    yield return dir;

                    if (recursive)
                        pendingDirs.Enqueue(dir);
                }
            }

            if (enumerationFailed)
                continue;

            if (pendingDirs.Count <= 0 || pendingDirs.Count % 100 != 0)
                continue;

            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static IEnumerable<string> GetDirectories(
        string path,
        bool recursive,
        string? nameSearchPattern)
    {
        if (!recursive && nameSearchPattern is not null)
            return Directory.EnumerateDirectories(path, nameSearchPattern);

        return Directory.EnumerateDirectories(path);
    }

    private static bool ExpectedDirectoryException(Exception ex)
    {
        return ex is UnauthorizedAccessException or DirectoryNotFoundException or PathTooLongException;
    }
}
