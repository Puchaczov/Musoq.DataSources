#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Musoq.Schema.DataSources;

using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Components.Text;

namespace Musoq.DataSources.Search.Components.Traversal;

internal sealed class SearchFileParallelOptions
{
    private const long DefaultBufferedOutputBytes = 32L * 1024 * 1024;
    private const long MinimumBufferedOutputBytes = 64 * 1024;
    private const long MaximumBufferedOutputBytes = 512L * 1024 * 1024;
    private const int MaximumDefaultWorkerCount = 8;

    public SearchFileParallelOptions(
        int workerCount,
        int maxInFlightFiles,
        int bufferedChunksPerFile = 2,
        int progressReportInterval = RowChunking.DefaultChunkSize,
        SearchFileOutputOrder outputOrder = SearchFileOutputOrder.FileEnumerationOrder,
        long bufferedOutputBytes = DefaultBufferedOutputBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxInFlightFiles);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferedChunksPerFile);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(progressReportInterval);
        if (maxInFlightFiles < workerCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxInFlightFiles),
                "The in-flight file bound must be at least the worker count.");
        }

        if (outputOrder is not SearchFileOutputOrder.FileEnumerationOrder and
            not SearchFileOutputOrder.CompletionOrder)
        {
            throw new ArgumentOutOfRangeException(nameof(outputOrder));
        }

        if (bufferedOutputBytes is < MinimumBufferedOutputBytes or > MaximumBufferedOutputBytes)
            throw new ArgumentOutOfRangeException(nameof(bufferedOutputBytes));

        WorkerCount = workerCount;
        MaxInFlightFiles = maxInFlightFiles;
        BufferedChunksPerFile = bufferedChunksPerFile;
        ProgressReportInterval = progressReportInterval;
        OutputOrder = outputOrder;
        BufferedOutputBytes = bufferedOutputBytes;
    }

    public static SearchFileParallelOptions Default { get; } = CreateDefault();

    public static SearchFileParallelOptions Sequential { get; } =
        new(workerCount: 1, maxInFlightFiles: 1, bufferedChunksPerFile: 1);

    public int WorkerCount { get; }

    public int MaxInFlightFiles { get; }

    public int BufferedChunksPerFile { get; }

    public int ProgressReportInterval { get; }

    public SearchFileOutputOrder OutputOrder { get; }

    public long BufferedOutputBytes { get; }

    public static SearchFileParallelOptions FromRuntimeSettings(
        IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var workerCount = ReadWorkerCount(settings);
        return new SearchFileParallelOptions(
            workerCount,
            checked(workerCount * 2),
            bufferedChunksPerFile: 2,
            outputOrder: SearchFileOutputOrder.CompletionOrder,
            bufferedOutputBytes: ReadBufferedOutputBytes(settings));
    }

    private static SearchFileParallelOptions CreateDefault()
    {
        var workerCount = Math.Clamp(
            checked(Environment.ProcessorCount * 2),
            1,
            MaximumDefaultWorkerCount);
        return new(
            workerCount,
            checked(workerCount * 2),
            bufferedChunksPerFile: 2,
            outputOrder: SearchFileOutputOrder.CompletionOrder);
    }

    private static int ReadWorkerCount(IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue("search.max_parallelism", out var value) ||
            string.IsNullOrWhiteSpace(value))
        {
            return Math.Clamp(checked(Environment.ProcessorCount * 2), 1, 8);
        }

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < 0 || parsed > 32)
        {
            throw new ArgumentException(
                "Runtime setting 'search.max_parallelism' must be 0 or an integer from 1 through 32.",
                nameof(settings));
        }

        return parsed == 0
            ? Math.Clamp(checked(Environment.ProcessorCount * 2), 1, 8)
            : parsed;
    }

    private static long ReadBufferedOutputBytes(IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue("search.buffered_output_bytes", out var value) ||
            string.IsNullOrWhiteSpace(value))
        {
            return DefaultBufferedOutputBytes;
        }

        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < MinimumBufferedOutputBytes ||
            parsed > MaximumBufferedOutputBytes)
        {
            throw new ArgumentException(
                "Runtime setting 'search.buffered_output_bytes' must be between 65536 and 536870912 bytes.",
                nameof(settings));
        }

        return parsed;
    }
}

internal enum SearchFileOutputOrder
{
    FileEnumerationOrder,
    CompletionOrder
}

internal static class SearchFileParallelCoordinator
{
    public static long Run<T>(
        Func<CancellationToken, IEnumerable<string>> enumerateFiles,
        IChunkWriter<T> destination,
        Action<string, IChunkWriter<T>, CancellationToken> processFile,
        SearchSliceWindow? acceptedWindow,
        Action<long>? reportRowsRead,
        CancellationToken cancellationToken,
        SearchFileParallelOptions? options = null,
        Func<IReadOnlyList<T>, long>? estimateChunkBytes = null,
        bool completeScan = false,
        bool stopWhenSliceSatisfied = true)
    {
        ArgumentNullException.ThrowIfNull(enumerateFiles);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(processFile);

        options ??= SearchFileParallelOptions.Default;
        cancellationToken.ThrowIfCancellationRequested();

        if (!completeScan && acceptedWindow?.IsSatisfied == true)
            return 0;

        var stopDuringDrain = stopWhenSliceSatisfied && !completeScan && acceptedWindow?.HasTake == true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = Channel.CreateBounded<WorkItem<T>>(new BoundedChannelOptions(
            options.MaxInFlightFiles)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false,
            AllowSynchronousContinuations = false
        });
        var workers = new Task[options.WorkerCount];
        var active = new List<WorkItem<T>>(options.MaxInFlightFiles);
        using var outputCredits = new SearchOutputCreditPool(options.BufferedOutputBytes);
        estimateChunkBytes ??= static chunk =>
            checked(Math.Max(1L, chunk.Count * 256L));
        var progress = reportRowsRead is null
            ? null
            : new RowProgressAccumulator(reportRowsRead, options.ProgressReportInterval);
        ExceptionDispatchInfo? firstFailure = null;

        for (var workerIndex = 0; workerIndex < workers.Length; workerIndex++)
        {
            workers[workerIndex] = Task.Run(
                () => RunWorker(
                    work.Reader,
                    processFile,
                    stopDuringDrain ? acceptedWindow!.EarlyChunkSize : null,
                    stop,
                    cancellationToken,
                    ref firstFailure),
                CancellationToken.None);
        }

        long emittedRows = 0;
        void ScheduleFile(string file, Action? notify = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(file);
            var item = new WorkItem<T>(
                file,
                options.BufferedChunksPerFile,
                outputCredits,
                estimateChunkBytes,
                notify);
            active.Add(item);
            work.Writer.WriteAsync(item, stop.Token).AsTask().GetAwaiter().GetResult();
        }

        long FinishSatisfied()
        {
            StopWork(stop, work, active, workers, progress);
            progress?.Flush();
            cancellationToken.ThrowIfCancellationRequested();
            firstFailure?.Throw();
            return emittedRows;
        }

        try
        {
            if (stopDuringDrain)
            {
                emittedRows = RunWithConcurrentTraversal(
                    enumerateFiles,
                    ScheduleFile,
                    exception => RecordFailure(exception, cancellationToken, stop.Token, ref firstFailure),
                    active,
                    destination,
                    acceptedWindow!,
                    progress,
                    options,
                    stop);

                if (acceptedWindow!.IsSatisfied)
                    return FinishSatisfied();
            }
            else
            {
                var files = enumerateFiles(stop.Token) ?? throw new InvalidOperationException(
                    "The Search file enumerator returned null.");
                foreach (var file in files)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    ArgumentException.ThrowIfNullOrEmpty(file);

                    while (active.Count >= options.MaxInFlightFiles)
                    {
                        emittedRows = checked(emittedRows + DrainNext(
                            active,
                            destination,
                            acceptedWindow,
                            progress,
                            options.OutputOrder,
                            stop.Token));

                        if (!completeScan && acceptedWindow?.IsSatisfied == true)
                            return FinishSatisfied();
                    }

                    ScheduleFile(file);
                }
            }

            work.Writer.TryComplete();
            while (active.Count > 0)
            {
                emittedRows = checked(emittedRows + DrainNext(
                    active,
                    destination,
                    acceptedWindow,
                    progress,
                    options.OutputOrder,
                    stop.Token));

                if (!completeScan && acceptedWindow?.IsSatisfied == true)
                    return FinishSatisfied();
            }

            progress?.Flush();
            WaitForWorkers(workers);
            firstFailure?.Throw();
            return emittedRows;
        }
        catch (Exception exception)
        {
            RecordFailure(
                exception,
                cancellationToken,
                stop.Token,
                ref firstFailure);
            StopWork(stop, work, active, workers, progress);
            progress?.Flush();

            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);

            firstFailure?.Throw();
            throw;
        }
    }

    private static long RunWithConcurrentTraversal<T>(
        Func<CancellationToken, IEnumerable<string>> enumerateFiles,
        Action<string, Action?> scheduleFile,
        Action<Exception> recordFailure,
        List<WorkItem<T>> active,
        IChunkWriter<T> destination,
        SearchSliceWindow acceptedWindow,
        RowProgressAccumulator? progress,
        SearchFileParallelOptions options,
        CancellationTokenSource stop)
    {
        var token = stop.Token;
        using var slots = new SemaphoreSlim(options.MaxInFlightFiles, options.MaxInFlightFiles);
        var candidates = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            SingleWriter = true,
            SingleReader = true
        });
        var wakeups = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite
        });
        void Notify() => wakeups.Writer.TryWrite(true);

        var traversal = Task.Run(async () =>
        {
            try
            {
                using var files = (enumerateFiles(token) ?? throw new InvalidOperationException(
                    "The Search file enumerator returned null.")).GetEnumerator();
                while (await candidates.Writer.WaitToWriteAsync(token).ConfigureAwait(false))
                {
                    // This permit covers MoveNext, the pending path, and the active work item.
                    await slots.WaitAsync(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (!files.MoveNext())
                    {
                        slots.Release();
                        break;
                    }

                    var file = files.Current;
                    ArgumentException.ThrowIfNullOrEmpty(file);
                    await candidates.Writer.WriteAsync(file, token).ConfigureAwait(false);
                    Notify();
                }
            }
            catch (Exception exception)
            {
                recordFailure(exception);
                stop.Cancel();
            }
            finally
            {
                candidates.Writer.TryComplete();
                Notify();
            }
        }, CancellationToken.None);

        var scopeExhausted = false;
        long emittedRows = 0;
        try
        {
            while (!acceptedWindow.IsSatisfied)
            {
                token.ThrowIfCancellationRequested();
                var previousCount = active.Count;
                if (TryDrainReadyFile(active, destination, acceptedWindow, progress, options.OutputOrder,
                        stopDuringDrain: true, token, out var drainedRows))
                {
                    emittedRows = checked(emittedRows + drainedRows);
                    if (active.Count < previousCount)
                        slots.Release();
                    continue;
                }

                if (candidates.Reader.TryRead(out var file))
                {
                    scheduleFile(file, Notify);
                    continue;
                }

                if (active.Count == 0 && candidates.Reader.Completion.IsCompleted)
                {
                    scopeExhausted = true;
                    break;
                }

                wakeups.Reader.ReadAsync(token).AsTask().GetAwaiter().GetResult();
            }

            return emittedRows;
        }
        finally
        {
            if (!scopeExhausted)
                stop.Cancel();
            traversal.GetAwaiter().GetResult();
        }
    }

    private static long DrainNext<T>(
        List<WorkItem<T>> active,
        IChunkWriter<T> destination,
        SearchSliceWindow? acceptedWindow,
        RowProgressAccumulator? progress,
        SearchFileOutputOrder outputOrder,
        CancellationToken cancellationToken)
    {
        if (active.Count == 0)
            throw new InvalidOperationException("There is no active Search file to drain.");

        if (outputOrder == SearchFileOutputOrder.CompletionOrder)
        {
            return DrainCompletionOrder(
                active,
                destination,
                acceptedWindow,
                progress,
                cancellationToken);
        }

        return DrainFile(active, 0, destination, acceptedWindow, progress, stopDuringDrain: false, cancellationToken);
    }

    /// <summary>
    ///     Drains whichever file has output ready instead of waiting for a
    ///     worker to complete. Waiting for completion first can deadlock when
    ///     that worker is blocked on its bounded output channel.
    /// </summary>
    private static long DrainCompletionOrder<T>(
        List<WorkItem<T>> active,
        IChunkWriter<T> destination,
        SearchSliceWindow? acceptedWindow,
        RowProgressAccumulator? progress,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            if (TryDrainReadyFile(active, destination, acceptedWindow, progress, SearchFileOutputOrder.CompletionOrder,
                    stopDuringDrain: false, cancellationToken, out var drainedRows))
                return drainedRows;

            var waiters = new Task[active.Count * 2];
            var waiterIndex = 0;
            for (var index = 0; index < active.Count; index++)
            {
                waiters[waiterIndex++] = active[index].CompletionTask;
                waiters[waiterIndex++] = active[index].WaitToReadAsync(cancellationToken).AsTask();
            }

            WaitForAny(waiters, cancellationToken);
        }
    }

    private static bool TryDrainReadyFile<T>(
        List<WorkItem<T>> active,
        IChunkWriter<T> destination,
        SearchSliceWindow? acceptedWindow,
        RowProgressAccumulator? progress,
        SearchFileOutputOrder outputOrder,
        bool stopDuringDrain,
        CancellationToken cancellationToken,
        out long drainedRows)
    {
        var count = outputOrder == SearchFileOutputOrder.FileEnumerationOrder
            ? Math.Min(active.Count, 1)
            : active.Count;
        for (var index = 0; index < count; index++)
        {
            var item = active[index];
            if (item.HasOutput)
            {
                drainedRows = DrainReady(item, destination, acceptedWindow, stopDuringDrain, cancellationToken);
                return true;
            }

            if (item.CompletionTask.IsCompleted)
            {
                drainedRows = DrainFile(
                    active, index, destination, acceptedWindow, progress, stopDuringDrain, cancellationToken);
                return true;
            }
        }

        drainedRows = 0;
        return false;
    }

    private static long DrainReady<T>(
        WorkItem<T> item,
        IChunkWriter<T> destination,
        SearchSliceWindow? acceptedWindow,
        bool stopDuringDrain,
        CancellationToken cancellationToken)
    {
        // Most files yield zero or one row. Grow on demand for dense results.
        var stagedRows = new List<T>();
        long emittedRows = 0;

        while (item.TryRead(out var queued))
        {
            DrainChunk(item, queued, destination, acceptedWindow, stopDuringDrain, stagedRows,
                cancellationToken, ref emittedRows);
            if (stopDuringDrain)
                break;
        }

        WriteDestination(
            destination,
            stagedRows,
            cancellationToken,
            ref emittedRows);
        item.RecordDrainedRows(emittedRows);
        return emittedRows;
    }

    private static void StopWork<T>(
        CancellationTokenSource stop,
        Channel<WorkItem<T>> work,
        List<WorkItem<T>> active,
        Task[] workers,
        RowProgressAccumulator? progress)
    {
        stop.Cancel();
        work.Writer.TryComplete();
        WaitForWorkers(workers);
        AddPendingProgress(active, progress);
        CompleteOutstanding(work, active);
    }

    private static void AddPendingProgress<T>(
        List<WorkItem<T>> active,
        RowProgressAccumulator? progress)
    {
        if (progress is null)
            return;

        foreach (var item in active)
            progress.Add(item.TakeDrainedRows());
    }

    // A verified, commutative reduction produces no row chunks. Queue only paths
    // and reserve one in-flight slot for each worker, including a busy consumer.
    internal static void Reduce(
        Func<CancellationToken, IEnumerable<string>> enumerateFiles,
        Action<string, CancellationToken> processFile,
        SearchFileParallelOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = Channel.CreateBounded<string>(new BoundedChannelOptions(
            options.MaxInFlightFiles - options.WorkerCount)
        {
            SingleWriter = true,
            SingleReader = options.WorkerCount == 1
        });
        ExceptionDispatchInfo? firstFailure = null;
        var workers = new Task[options.WorkerCount];
        for (var index = 0; index < workers.Length; index++)
            workers[index] = Task.Run(() => RunQueue(work.Reader, path =>
            {
                processFile(path, stop.Token);
                return false;
            }, null, stop, cancellationToken, ref firstFailure), CancellationToken.None);

        try
        {
            foreach (var file in enumerateFiles(stop.Token))
            {
                stop.Token.ThrowIfCancellationRequested();
                if (!work.Writer.TryWrite(file))
                    work.Writer.WriteAsync(file, stop.Token).AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception exception)
        {
            RecordFailure(exception, cancellationToken, stop.Token, ref firstFailure);
            stop.Cancel();
        }
        finally
        {
            work.Writer.TryComplete();
            WaitForWorkers(workers);
        }

        cancellationToken.ThrowIfCancellationRequested();
        firstFailure?.Throw();
    }

    private static void RunWorker<T>(
        ChannelReader<WorkItem<T>> reader,
        Action<string, IChunkWriter<T>, CancellationToken> processFile,
        int? windowSize,
        CancellationTokenSource stop,
        CancellationToken callerCancellationToken,
        ref ExceptionDispatchInfo? firstFailure)
    {
        RunQueue(reader, item =>
        {
            var writer = new ChannelChunkWriter<T>(item, stop.Token);
            processFile(item.FilePath, writer, stop.Token);
            item.Complete();
            // The item alone covers the full window, including SKIP. Earlier files
            // are already assigned. Leave the global slice decision to the drain.
            return windowSize.HasValue && writer.Published >= windowSize.Value;
        }, static (item, error) => item.Complete(error), stop, callerCancellationToken, ref firstFailure);
    }

    private static void RunQueue<T>(
        ChannelReader<T> reader,
        Func<T, bool> process,
        Action<T, Exception>? fail,
        CancellationTokenSource stop,
        CancellationToken callerCancellationToken,
        ref ExceptionDispatchInfo? firstFailure)
    {
        var workerLease = false;
        try
        {
            SearchMemoryCreditGate.AcquireWorker(stop.Token);
            workerLease = true;
            while (reader.WaitToReadAsync(stop.Token).AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out var item))
                {
                    try
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        if (process(item))
                            return;
                    }
                    catch (Exception exception)
                    {
                        RecordFailure(
                            exception,
                            callerCancellationToken,
                            stop.Token,
                            ref firstFailure);
                        fail?.Invoke(item, exception);
                        stop.Cancel();
                        return;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            RecordFailure(
                exception,
                callerCancellationToken,
                stop.Token,
                ref firstFailure);
            stop.Cancel();
        }
        finally
        {
            if (workerLease)
                SearchMemoryCreditGate.ReleaseWorker();
        }
    }

    private static long DrainFile<T>(
        List<WorkItem<T>> active,
        int index,
        IChunkWriter<T> destination,
        SearchSliceWindow? acceptedWindow,
        RowProgressAccumulator? progress,
        bool stopDuringDrain,
        CancellationToken cancellationToken)
    {
        var item = active[index];
        // Most files yield zero or one row. Grow on demand for dense results.
        var stagedRows = new List<T>();
        long emittedRows = 0;

        while (!(stopDuringDrain && acceptedWindow!.IsSatisfied) &&
               item.WaitToReadAsync(cancellationToken).AsTask().GetAwaiter().GetResult())
        {
            while (item.TryRead(out var queued))
            {
                DrainChunk(item, queued, destination, acceptedWindow, stopDuringDrain, stagedRows,
                    cancellationToken, ref emittedRows);
                if (stopDuringDrain && acceptedWindow!.IsSatisfied)
                    break;
            }
        }

        WriteDestination(destination, stagedRows, cancellationToken, ref emittedRows);
        item.RecordDrainedRows(emittedRows);
        progress?.Add(item.TakeDrainedRows());
        if (!(stopDuringDrain && acceptedWindow!.IsSatisfied))
        {
            active.RemoveAt(index);
            item.Dispose();
        }
        return emittedRows;
    }

    private static void DrainChunk<T>(
        WorkItem<T> item,
        QueuedChunk<T> queued,
        IChunkWriter<T> destination,
        SearchSliceWindow? acceptedWindow,
        bool stopDuringDrain,
        List<T> stagedRows,
        CancellationToken cancellationToken,
        ref long emittedRows)
    {
        try
        {
            foreach (var row in queued.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (acceptedWindow is not null && !acceptedWindow.TryAccept())
                    continue;

                stagedRows.Add(row);
                if (stagedRows.Count >= RowChunking.DefaultChunkSize)
                    WriteDestination(destination, stagedRows, cancellationToken, ref emittedRows);
                if (stopDuringDrain && acceptedWindow!.IsSatisfied)
                    break;
            }
        }
        finally
        {
            item.ReleaseCredit(queued.CreditBytes);
        }
    }

    private sealed class RowProgressAccumulator
    {
        private readonly Action<long> _reportRowsRead;
        private readonly long _reportInterval;
        private long _pendingRows;

        public RowProgressAccumulator(
            Action<long> reportRowsRead,
            int reportInterval)
        {
            _reportRowsRead = reportRowsRead ?? throw new ArgumentNullException(nameof(reportRowsRead));
            _reportInterval = reportInterval;
        }

        public void Add(long rows)
        {
            if (rows <= 0)
                return;

            _pendingRows = checked(_pendingRows + rows);
            if (_pendingRows >= _reportInterval)
                Flush();
        }

        public void Flush()
        {
            if (_pendingRows == 0)
                return;

            var rows = _pendingRows;
            _pendingRows = 0;
            _reportRowsRead(rows);
        }
    }

    private static void WriteDestination<T>(
        IChunkWriter<T> destination,
        List<T> stagedRows,
        CancellationToken cancellationToken,
        ref long emittedRows)
    {
        if (stagedRows.Count == 0)
            return;

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            destination.Write(stagedRows.ToArray());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SearchOutputException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new SearchOutputException(
                SearchDiagnosticCatalog.OutputFailed(),
                exception);
        }

        emittedRows = checked(emittedRows + stagedRows.Count);
        stagedRows.Clear();
    }

    private static void RecordFailure(
        Exception exception,
        CancellationToken callerCancellationToken,
        CancellationToken stopToken,
        ref ExceptionDispatchInfo? firstFailure)
    {
        if (callerCancellationToken.IsCancellationRequested ||
            stopToken.IsCancellationRequested)
        {
            return;
        }

        Interlocked.CompareExchange(
            ref firstFailure,
            ExceptionDispatchInfo.Capture(exception),
            null);
    }

    private static void CompleteOutstanding<T>(
        Channel<WorkItem<T>> work,
        List<WorkItem<T>> active)
    {
        while (work.Reader.TryRead(out var queued))
            queued.Dispose();

        while (active.Count > 0)
        {
            var last = active.Count - 1;
            active[last].Dispose();
            active.RemoveAt(last);
        }
    }

    private static void WaitForWorkers(Task[] workers)
    {
        try
        {
            Task.WhenAll(workers).GetAwaiter().GetResult();
        }
        catch (AggregateException)
        {
            // Worker failures are captured before their output channel is
            // completed, so the first failure can be rethrown with its type.
        }
    }

    private static void WaitForAny(
        Task[] tasks,
        CancellationToken cancellationToken)
    {
        foreach (var task in tasks)
            EnsureFaultObservation(task);

        SearchTestHooks.BeforeParallelWait();

        if (!cancellationToken.CanBeCanceled)
        {
            Task.WhenAny(tasks).GetAwaiter().GetResult();
            ObserveFaults(tasks);
            return;
        }

        var cancellation = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true),
            cancellation);
        var waiters = new Task[tasks.Length + 1];
        Array.Copy(tasks, waiters, tasks.Length);
        waiters[^1] = cancellation.Task;
        Task.WhenAny(waiters).GetAwaiter().GetResult();
        ObserveFaults(tasks);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void EnsureFaultObservation(Task task)
    {
        if (task.IsFaulted)
        {
            ObserveFault(task);
            return;
        }

        if (task.IsCompleted)
            return;

        _ = task.ContinueWith(
            static completed => ObserveFault(completed),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted |
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void ObserveFaults(IEnumerable<Task> tasks)
    {
        foreach (var task in tasks)
            ObserveFault(task);
    }

    private static void ObserveFault(Task task)
    {
        if (!task.IsFaulted)
            return;

        var exception = task.Exception;
        if (exception is not null)
            SearchTestHooks.TaskExceptionObserved(exception);
    }

    private readonly record struct QueuedChunk<T>(
        IReadOnlyList<T> Rows,
        long CreditBytes);

    private sealed class WorkItem<T> : IDisposable
    {
        public WorkItem(
            string filePath,
            int bufferedChunksPerFile,
            SearchOutputCreditPool outputCredits,
            Func<IReadOnlyList<T>, long> estimateChunkBytes,
            Action? notify)
        {
            FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
            _outputCredits = outputCredits ?? throw new ArgumentNullException(nameof(outputCredits));
            _estimateChunkBytes = estimateChunkBytes ?? throw new ArgumentNullException(nameof(estimateChunkBytes));
            _notify = notify;
            _capacity = bufferedChunksPerFile;
        }

        // Keep the first chunk inline until a second chunk or a waiting
        // reader needs the channel. Promotion under the same lock transfers
        // the first chunk and its existing credit into the bounded queue.
        private readonly int _capacity;
        private readonly Lock _gate = new();
        private QueuedChunk<T>? _first;
        private Channel<QueuedChunk<T>>? _output;

        private Channel<QueuedChunk<T>> GetChannel()
        {
            if (_output is not null)
                return _output;

            _output = Channel.CreateBounded<QueuedChunk<T>>(new BoundedChannelOptions(_capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false
            });
            if (_first is { } queued)
            {
                _output.Writer.TryWrite(queued);
                _first = null;
            }
            return _output;
        }

        public string FilePath { get; }

        public bool HasOutput
        {
            get
            {
                lock (_gate)
                    return _first.HasValue || _output?.Reader.TryPeek(out _) == true;
            }
        }

        public bool TryRead(out QueuedChunk<T> chunk)
        {
            lock (_gate)
            {
                if (_output is not null)
                    return _output.Reader.TryRead(out chunk);

                chunk = _first.GetValueOrDefault();
                var available = _first.HasValue;
                _first = null;
                return available;
            }
        }

        public ValueTask<bool> WaitToReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_output is null && (_first.HasValue || CompletionTask.IsCompleted))
                    return ValueTask.FromResult(_first.HasValue);
                return GetChannel().Reader.WaitToReadAsync(token);
            }
        }

        public ValueTask WriteAsync(QueuedChunk<T> chunk, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_output is null && !_first.HasValue)
                {
                    _first = chunk;
                    return ValueTask.CompletedTask;
                }
                return GetChannel().Writer.WriteAsync(chunk, token);
            }
        }

        public Task CompletionTask => _completion.Task;

        public long EstimateChunkBytes(IReadOnlyList<T> chunk)
        {
            return Math.Max(1L, _estimateChunkBytes(chunk));
        }

        public long MaximumChunkBytes => _outputCredits.MaximumChunkBytes;

        public long AcquireCredit(long requestedBytes, CancellationToken cancellationToken)
        {
            return _outputCredits.Acquire(requestedBytes, cancellationToken);
        }

        public void ReleaseCredit(long creditedBytes)
        {
            _outputCredits.Release(creditedBytes);
        }

        public void Complete(Exception? exception = null)
        {
            lock (_gate)
            {
                if (CompletionTask.IsCompleted)
                    return;
                if (exception is not null)
                    GetChannel();
                _output?.Writer.TryComplete(exception);
                _completion.SetResult(true);
            }
            Notify();
        }

        public void Notify() => _notify?.Invoke();

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            Complete();
            while (TryRead(out var queued))
                ReleaseCredit(queued.CreditBytes);
        }

        public void RecordDrainedRows(long rows)
        {
            _drainedRows = checked(_drainedRows + rows);
        }

        public long TakeDrainedRows()
        {
            var rows = _drainedRows;
            _drainedRows = 0;
            return rows;
        }

        private readonly TaskCompletionSource<bool> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SearchOutputCreditPool _outputCredits;
        private readonly Func<IReadOnlyList<T>, long> _estimateChunkBytes;
        private readonly Action? _notify;
        private long _drainedRows;
        private bool _disposed;
    }

    private sealed class ChannelChunkWriter<T>(
        WorkItem<T> item,
        CancellationToken cancellationToken) : IChunkWriter<T>
    {
        public CancellationToken CancellationToken => cancellationToken;

        public long Published { get; private set; }

        public void Write(IReadOnlyList<T> chunk)
        {
            ArgumentNullException.ThrowIfNull(chunk);

            var offset = 0;
            while (offset < chunk.Count)
            {
                var count = chunk.Count - offset;
                var segment = Slice(chunk, offset, count);
                while (count > 1 && item.EstimateChunkBytes(segment) > item.MaximumChunkBytes)
                {
                    count = (count + 1) / 2;
                    segment = Slice(chunk, offset, count);
                }

                var requestedBytes = item.EstimateChunkBytes(segment);
                var creditedBytes = item.AcquireCredit(requestedBytes, cancellationToken);
                try
                {
                    item.WriteAsync(new QueuedChunk<T>(segment, creditedBytes), cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
                catch
                {
                    item.ReleaseCredit(creditedBytes);
                    throw;
                }

                Published += count;
                item.Notify();
                offset = checked(offset + count);
            }
        }

        private static IReadOnlyList<T> Slice(
            IReadOnlyList<T> source,
            int offset,
            int count)
        {
            if (offset == 0 && count == source.Count)
                return source;

            var result = new T[count];
            for (var index = 0; index < count; index++)
                result[index] = source[offset + index];

            return result;
        }
    }
}
