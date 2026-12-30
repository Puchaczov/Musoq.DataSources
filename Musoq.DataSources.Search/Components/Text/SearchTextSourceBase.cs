#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Musoq.DataSources.Common;
using Musoq.DataSources.Search.Sources;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Bytes;
using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Execution;
using Musoq.DataSources.Search.Components.Many;
using Musoq.DataSources.Search.Components.Planning;
using Musoq.DataSources.Search.Components.Traversal;

namespace Musoq.DataSources.Search.Components.Text;

internal abstract class SearchTextSourceBase<TRow> : RowSourceBase<TRow>
{
    private const string SearchSourceName = "search";
    private readonly bool _sharedPrefix;

    private readonly SearchRequest _request;
    private readonly Func<TRow, bool>? _acceptedRow;
    private readonly SourceExecutionContext _executionContext;
    private readonly Func<string, TextReader> _readerFactory;
    private readonly bool _classifyBinaryFiles;
    private readonly SearchScopeCounters? _scopeCounters;
    private readonly SearchFileParallelOptions _parallelOptions;

    internal SearchTerminalSummary? LastExecution { get; private set; }

    protected SearchTextSourceBase(
        SearchRequest request,
        SourceExecutionContext executionContext,
        Func<string, TextReader>? readerFactory = null,
        SearchScopeCounters? scopeCounters = null,
        SearchFileParallelOptions? parallelOptions = null)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _executionContext = executionContext ?? throw new ArgumentNullException(nameof(executionContext));
        _acceptedRow = TypedPredicatePlan.Get<TRow>(executionContext.Plan);
        _classifyBinaryFiles = readerFactory is null;
        _readerFactory = readerFactory ?? (path => SearchTextReader.Open(path, _request.EncodingMode, _executionContext.WarningReporter));
        _sharedPrefix = SearchSharedTextPrefix.IsEnabled(executionContext.SourceRuntimeSettings);
        if (_sharedPrefix && request.RecordMode != SearchRecordMode.PhysicalLine)
            throw new SearchRequestException(SearchDiagnosticCatalog.InvalidArgument(SearchSharedTextPrefix.SettingName));
        _scopeCounters = scopeCounters;
        _parallelOptions = parallelOptions ?? (readerFactory is null
            ? SearchFileParallelOptions.FromRuntimeSettings(executionContext.SourceRuntimeSettings)
            : SearchFileParallelOptions.Sequential);
    }

    protected abstract SearchTextRowSink<TRow> CreateSink(
        string relativePath,
        string literal,
        IChunkWriter<TRow> writer,
        SearchProjectionRequirements projection,
        SearchContextOptions context,
        SearchEvidenceHandle? evidence,
        Func<TRow, bool>? acceptedRow,
        Action<long> rowsWritten,
        SearchResourceBudget resourceBudget);


    protected override void CollectChunks(IChunkWriter<TRow> writer)
    {
        var progress = new DataSourceProgressReporter(_executionContext, SearchSourceName);
        progress.Begin();
        var totalRowsProcessed = 0L;
        CancellationTokenSource? linkedCancellation = null;
        var cancellationToken = writer.CancellationToken;
        var scopeCounters = _scopeCounters ?? new SearchScopeCounters();
        var resourceBudget = new SearchResourceBudget(_request.Limits);
        var pathPatterns = new SearchPathPatterns(_executionContext, typeof(TRow) != typeof(Musoq.DataSources.Search.Entities.SearchCount));
        resourceBudget.Patterns = pathPatterns.Execution;
        var opensBefore = scopeCounters.ContentOpenAttempts;
        var accounting = new SearchExecutionAccounting(
            Guid.NewGuid().ToString("N"),
            pathPatterns.Fingerprint(SearchScopeFingerprint.Create(_request.Root, _request.Scope)));
        Exception? terminalException = null;

        try
        {
            if (_executionContext.EndWorkToken.CanBeCanceled &&
                !_executionContext.EndWorkToken.Equals(writer.CancellationToken))
            {
                linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    writer.CancellationToken,
                    _executionContext.EndWorkToken);
                cancellationToken = linkedCancellation.Token;
            }

            cancellationToken.ThrowIfCancellationRequested();

            string rootPath;
            try
            {
                rootPath = Path.GetFullPath(_request.Root);
            }
            catch (ArgumentException exception)
            {
                throw new SearchRequestException(
                    SearchDiagnosticCatalog.InvalidArgument("root"),
                    exception);
            }

            accounting.SetScopeResolved(
                File.Exists(rootPath) || Directory.Exists(rootPath));

            var regex = _request.PatternMode == SearchPatternMode.Regex
                ? SearchRegexBackend.Compile(
                    _request.Literal,
                    _request.CaseMode,
                    _request.WholeWord,
                    _request.Limits.MaxPatternLength,
                    _request.Limits.MaxPatternCompilationMilliseconds)
                : null;
            var needle = _classifyBinaryFiles && !_sharedPrefix ? Utf8LiteralScan.Compile<TRow>(_request) : null;
            var literalPlan = regex is null
                ? new LiteralMatcher(_request.Literal, _request.CaseMode, _request.WholeWord)
                : null;
            var workers = new System.Collections.Concurrent.ConcurrentBag<LiteralMatcher>();
            if (literalPlan is not null)
                workers.Add(literalPlan);
            var relativeRoot = File.Exists(rootPath)
                ? Path.GetDirectoryName(rootPath) ?? rootPath
                : rootPath;
            var projection = SearchProjectionRequirements.From(_executionContext);
            var acceptedRow = _acceptedRow;
            var acceptedWindow = SearchSliceWindow.Create(
                _executionContext.Plan.AcceptedSkip,
                _executionContext.Plan.AcceptedTake);
            var completeScan = typeof(TRow) == typeof(Musoq.DataSources.Search.Entities.SearchCount);
            var earlyDelivery = !_sharedPrefix && !completeScan && acceptedWindow?.HasTake == true;

            var lineLimit = earlyDelivery && acceptedRow is null && typeof(TRow) == typeof(Musoq.DataSources.Search.Entities.SearchLine)
                ? acceptedWindow!.EarlyChunkSize
                : null;

            void ProcessFile(
                string file,
                IChunkWriter<TRow> fileWriter,
                CancellationToken fileCancellationToken)
            {
                try
                {
                    using var smallInput = SearchSmallFileBuffer.Observe(
                        file, fileCancellationToken, _sharedPrefix, _classifyBinaryFiles, _request.EncodingMode,
                        resourceBudget, pathPatterns.Enabled, out var fileBudget, out var sourceObservation, out var shared);

                    void VerifySource()
                    {
                        if (shared is null)
                            sourceObservation.EnsureCurrent(fileCancellationToken);
                        else
                            shared.EnsureCurrent(fileCancellationToken);
                    }

                    using var buffer = SearchCharBuffer.Rent();
                    Func<string, TextReader> readerFactory = shared is null
                        ? _readerFactory
                        : _ => shared.OpenReader(_executionContext.WarningReporter);
                    using var scan = needle is null ? null : new Utf8LiteralScan(
                        needle, _request.Literal, typeof(TRow), projection.RetainLineText,
                        _request.CaseMode == SearchCaseMode.Insensitive, lineLimit);
                    if (_classifyBinaryFiles)
                    {
                        scopeCounters.IncrementContentOpenAttempts();
                        var isBinary = shared is not null
                            ? SearchBinaryPolicy.IsBinaryReader(file, shared.OpenReader(), buffer, fileCancellationToken)
                            : smallInput is not null
                            ? SearchBinaryPolicy.IsBinaryBytes(
                                file,
                                smallInput.Array,
                                smallInput.Length,
                                _request.EncodingMode,
                                buffer,
                                fileCancellationToken, scan)
                            : SearchBinaryPolicy.IsBinaryFile(
                                file,
                                _request.EncodingMode,
                                buffer,
                                fileCancellationToken, scan);
                        if (isBinary)
                        {
                            scopeCounters.IncrementBinaryFilesSkipped();
                            accounting.RecordBinaryFileSkipped();
                            VerifySource();
                            accounting.RecordFileCompleted(
                                bytesScanned: 0,
                                occurrences: 0,
                                matchingLines: 0,
                                matched: false);
                            return;
                        }

                        if (smallInput is not null && scan?.Complete != true)
                        {
                            readerFactory = _ => SearchTextReader.Open(
                                smallInput.Array,
                                smallInput.Length,
                                _request.EncodingMode, _executionContext.WarningReporter);
                        }
                    }

                    if (smallInput is null && scan?.Complete != true)
                        scopeCounters.IncrementContentOpenAttempts();
                    accounting.RecordFileOpened();
                    // A completed literal total has no path, context or output row.
                    // Preserve the same file accounting and identity check before merging it.
                    if (writer is SearchTotalWriter reduction && scan?.Complete == true)
                    {
                        accounting.RecordFileRead();
                        VerifySource();
                        fileCancellationToken.ThrowIfCancellationRequested();
                        var (occurrences, lines) = scan.Totals;
                        reduction.CompleteFile(occurrences, lines);
                        accounting.RecordFileCompleted(fileBudget.ReservedBytes, occurrences, lines, occurrences > 0);
                        return;
                    }

                    var relativePath = SearchTextPath.GetRelativePath(relativeRoot, file);
                    var evidence = projection.RetainContext &&
                                   _request.Context.IsEnabled &&
                                   _classifyBinaryFiles
                        ? shared is not null
                            ? SearchEvidenceHandle.Capture(shared, _request.EncodingMode)
                            : smallInput is null
                            ? SearchEvidenceHandle.Capture(
                                file,
                                _request.EncodingMode,
                                fileCancellationToken)
                            : SearchEvidenceHandle.Capture(
                                smallInput.Array,
                                smallInput.Length,
                                sourceObservation,
                                _request.EncodingMode)
                        : null;
                    using var sink = CreateSink(
                        relativePath,
                        _request.Literal,
                        fileWriter,
                        projection,
                        projection.RetainContext
                            ? _request.Context
                            : SearchContextOptions.Disabled,
                        evidence,
                        acceptedRow,
                        static _ => { },
                        resourceBudget);
                    if (earlyDelivery)
                        sink.ConfigureEarlyDelivery(acceptedWindow!.EarlyChunkSize, VerifySource);

                    if (scan?.Complete == true)
                    {
                        accounting.RecordFileRead();
                        if (scan.NeedsReplay)
                            VerifySource();
                        scan.Deliver(file, sink, fileCancellationToken);
                    }
                    else if (_request.PatternMode == SearchPatternMode.Literal)
                    {
                        if (!workers.TryTake(out var literalMatcher))
                            literalMatcher = literalPlan!.CreateWorker();
                        SearchTextScanner.ScanFile(
                            literalMatcher,
                            file,
                            buffer,
                            [],
                            fileCancellationToken,
                            readerFactory,
                            sink,
                            accounting.RecordFileRead,
                            _request.HasExplicitMaxRecordBytes
                                ? _request.MaxRecordBytes
                                : SearchResourceLimits.Unlimited,
                            _request.EncodingMode);
                        workers.Add(literalMatcher);
                    }
                    else
                    {
                        SearchRegexScanner.ScanFile(
                            regex ?? throw new InvalidOperationException(
                                "The Search regex was not compiled for regex mode."),
                            file,
                            buffer,
                            _request.WholeWord,
                            _request.EncodingMode,
                            _request.RecordMode,
                            _request.MaxRecordBytes,
                            fileCancellationToken,
                            readerFactory,
                            sink,
                            _request.RecordFraming,
                            accounting.RecordFileRead,
                            _request.MaxRecordBytes);
                    }

                    if (sink.HasPublishedWindow) return;
                    VerifySource();
                    fileCancellationToken.ThrowIfCancellationRequested();
                    if (writer is SearchTotalWriter totals)
                        totals.CompleteFile(sink.OccurrencesObserved, sink.MatchingLinesObserved);
                    else
                    {
                        sink.CompleteFile(fileBudget.ReservedBytes);
                        fileCancellationToken.ThrowIfCancellationRequested();
                        sink.Flush();
                    }
                    accounting.RecordFileCompleted(
                        fileBudget.ReservedBytes,
                        sink.OccurrencesObserved,
                        sink.MatchingLinesObserved,
                        sink.OccurrencesObserved > 0);
                }
                catch (Exception exception)
                {
                    if (exception is not OperationCanceledException &&
                        exception is not ISearchDiagnosticException &&
                        (exception is IOException ||
                         exception is UnauthorizedAccessException ||
                         exception is NotSupportedException))
                    {
                        exception = new SearchSourceReadException(
                            SearchDiagnosticCatalog.SourceReadFailed(file),
                            exception);
                    }

                    if (exception is not OperationCanceledException)
                    {
                        var failure = SearchTerminalFailure.From(exception);
                        accounting.RecordFileFailed(failure.Code, failure.Path ?? file);
                    }

                    throw;
                }
            }

            try
            {
                void ReportRowsRead(long rowsRead)
                {
                    totalRowsProcessed = checked(totalRowsProcessed + rowsRead);
                    accounting.RecordObservedRows(rowsRead);
                    progress.RowsRead(rowsRead);
                }

                if (writer is SearchTotalWriter && _parallelOptions.MaxInFlightFiles > _parallelOptions.WorkerCount)
                {
                    SearchFileParallelCoordinator.Reduce(
                        token => EnumerateEligibleFiles(rootPath, token),
                        (file, token) => ProcessFile(file, writer, token),
                        _parallelOptions,
                        cancellationToken);
                }
                else
                {
                    SearchFileParallelCoordinator.Run(
                        token => EnumerateEligibleFiles(rootPath, token),
                        writer,
                        ProcessFile,
                        acceptedWindow,
                        ReportRowsRead,
                        cancellationToken,
                        _parallelOptions,
                        estimateChunkBytes: SearchRowSizeEstimator.EstimateChunk,
                        completeScan: completeScan,
                        stopWhenSliceSatisfied: !_sharedPrefix);
                }

                if (writer is SearchTotalWriter totals)
                    ReportRowsRead(totals.Count);

                IEnumerable<string> EnumerateEligibleFiles(
                    string searchRoot,
                    CancellationToken token)
                {
                    foreach (var file in SearchScopeTraversal.Enumerate(
                                 searchRoot,
                                 _request.Scope,
                                 token,
                                 scopeCounters))
                    {
                        accounting.RecordCandidate();
                        if (pathPatterns.Enabled)
                        {
                            resourceBudget.ObserveCandidate();
                            if (!pathPatterns.Matches(SearchTextPath.GetRelativePath(relativeRoot, file))) continue;
                        }
                        accounting.RecordEligibleFile();
                        yield return file;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is ISearchDiagnosticException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is IOException or
                UnauthorizedAccessException or
                ArgumentException or
                NotSupportedException)
            {
                throw new SearchSourceAccessException(
                    SearchDiagnosticCatalog.SourceOpenFailed(rootPath),
                    exception);
            }
        }
        catch (Exception exception)
        {
            terminalException = exception;
            throw;
        }
        finally
        {
            pathPatterns.Execution.ContentOpened(scopeCounters.ContentOpenAttempts - opensBefore);
            pathPatterns.Execution.Report(_executionContext);
            _executionContext.Diagnostics.AddMetric("Search.VisitedCandidates", accounting.VisitedCandidates);
            _executionContext.Diagnostics.AddMetric("Search.EligibleFiles", accounting.EligibleFiles);
            _executionContext.Diagnostics.AddMetric("Search.PathRejectedFiles", pathPatterns.Execution.Rejected);
            linkedCancellation?.Dispose();
            progress.End(totalRowsProcessed);

            var terminalFailure = terminalException is null
                ? default
                : SearchTerminalFailure.From(terminalException);
            if (terminalException is not null)
            {
                accounting.RecordFailure(
                    terminalFailure.Code,
                    terminalFailure.Path);
            }

            var outcome = terminalException is null
                ? typeof(TRow) != typeof(Musoq.DataSources.Search.Entities.SearchCount) && IsQuerySatisfied(_executionContext, accounting)
                    ? SearchOutcome.QuerySatisfied
                    : SearchOutcome.ScopeExhausted
                : CanRetainPartialPrefix(terminalException, accounting)
                    ? SearchOutcome.Partial
                    : SearchOutcome.Failed;
            var terminalReason = outcome switch
            {
                SearchOutcome.QuerySatisfied => "take-reached",
                SearchOutcome.ScopeExhausted => SuccessfulReason(accounting),
                _ => terminalFailure.Reason
            };

            LastExecution = accounting.Finish(
                outcome,
                terminalReason,
                scopeCounters.FilesConsidered,
                terminalFailure.Code,
                terminalFailure.Path) with
            {
                PathRejectedFiles = pathPatterns.Execution.Rejected,
                VisitedCandidates = accounting.VisitedCandidates
            };
        }
    }

    private static bool IsQuerySatisfied(
        SourceExecutionContext executionContext,
        SearchExecutionAccounting accounting)
    {
        return executionContext.Plan.AcceptedTake == 0 ||
               accounting.ObservedRows > 0 &&
               executionContext.Plan.AcceptedTake is not null &&
               accounting.ObservedRows >= executionContext.Plan.AcceptedTake.Value;
    }

    private bool CanRetainPartialPrefix(
        Exception terminalException,
        SearchExecutionAccounting accounting)
    {
        return _request.PartialPolicy == SearchPartialPolicy.Allow &&
               accounting.ObservedRows > 0 &&
               terminalException is not SearchRequestException &&
               terminalException is not SearchPatternException &&
               terminalException is not SearchEncodingException &&
               terminalException is not SearchRecordFramingException;
    }

    private static string SuccessfulReason(SearchExecutionAccounting accounting)
    {
        if (accounting.EligibleFiles == 0)
            return "no-eligible-files";

        if (accounting.BinaryFilesSkipped == accounting.EligibleFiles &&
            accounting.BinaryFilesSkipped > 0)
        {
            return "binary-skipped-by-policy";
        }

        return accounting.Occurrences == 0
            ? "no-match"
            : "completed-scan";
    }
}

internal static class SearchTextPath
{
    public static string GetRelativePath(string relativeRoot, string filePath)
    {
        var relativePath = Path.GetRelativePath(relativeRoot, filePath)
            .Replace(Path.DirectorySeparatorChar, '/');
        if (Path.AltDirectorySeparatorChar != Path.DirectorySeparatorChar)
            relativePath = relativePath.Replace(Path.AltDirectorySeparatorChar, '/');

        return relativePath;
    }
}
