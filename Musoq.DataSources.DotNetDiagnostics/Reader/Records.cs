namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record DominatorRow(
    int RuntimeId,
    long Address,
    long? ImmediateDominator,
    long RetainedBytes,
    int DominatedObjectCount
);

public sealed record PathRow(
    int RuntimeId,
    long Address,
    string? TypeName,
    int Depth,
    long? ParentAddress,
    string? ReferenceName
);

public sealed record SegmentRow(int RuntimeId, long StartAddress, long EndAddress, string Kind);

public sealed record ObjectRow(
    int RuntimeId,
    long Address,
    string? TypeName,
    long SizeBytes,
    string Generation
);

public sealed record TypeRow(int RuntimeId, string? TypeName, long ObjectCount, long TotalBytes);

public sealed record ReferenceRow(
    int RuntimeId,
    long SourceAddress,
    long TargetAddress,
    string? ReferenceName,
    bool IsDependent
);

public sealed record RootRow(int RuntimeId, long ObjectAddress, string RootKind);

public sealed record HandleRow(
    int RuntimeId,
    long HandleAddress,
    long ObjectAddress,
    string HandleKind,
    bool IsStrong,
    long? DependentAddress
);

public sealed record SpanRow(
    string TraceId,
    int ProcessId,
    int? ThreadId,
    int StartThreadId,
    int EndThreadId,
    string ProviderName,
    string OperationName,
    string? ActivityId,
    string? ParentActivityId,
    int? StackId,
    long StartUs,
    long EndUs,
    long DurationUs
);

public sealed record WorkerRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    string EventName,
    int? ActiveWorkers,
    int? NewWorkers
);

public sealed record TaskRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    int TaskId,
    int? OriginatingTaskId,
    string EventName,
    string? ActivityId
);

public sealed record ExceptionRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    string ExceptionType,
    int? StackId,
    string? ActivityId
);

public sealed record PauseRow(
    string TraceId,
    int ProcessId,
    int RuntimeId,
    int? CollectionId,
    int? Generation,
    string Reason,
    long StartUs,
    long EndUs,
    long DurationUs
);

public sealed record HeapStatsRow(
    string TraceId,
    int ProcessId,
    long TimestampUs,
    long TotalHeapSize,
    long TotalPromoted,
    long Generation0Bytes,
    long Generation1Bytes,
    long Generation2Bytes,
    long LargeObjectBytes,
    long? PinnedObjectBytes
);

public sealed record FinalizerRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    string? TypeName,
    long ObjectAddress
);

public sealed record CounterRow(
    string TraceId,
    int ProcessId,
    long TimestampUs,
    string ProviderName,
    string CounterName,
    double? Mean,
    double? Increment,
    double? IntervalSeconds,
    string? Units
);

public sealed record StackRow(string TraceId, int StackId, int FrameCount);

public sealed record FrameRow(
    string TraceId,
    int StackId,
    int Depth,
    int? MethodIndex,
    string? ModuleName,
    string? MethodName,
    string AddressHex
);

public sealed record MethodRow(
    string TraceId,
    int MethodIndex,
    string? ModuleName,
    string? MethodName
);

public sealed record ModuleRow(string TraceId, int ModuleIndex, string ModuleName);

public sealed record AssemblyRow(
    string TraceId,
    int ProcessId,
    long TimestampUs,
    long AssemblyId,
    string AssemblyName,
    string EventName
);

public sealed record JitRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long ModuleId,
    string? ModuleName,
    string MethodName,
    long StartUs,
    long EndUs,
    long DurationUs
);

public sealed record ProcessRow(string TraceId, int ProcessId, string ProcessName);

public sealed record ThreadRow(string TraceId, int ProcessId, int ThreadId);

public sealed record ProviderRow(string TraceId, string ProviderName, long EventCount);

public sealed record EventTypeRow(
    string TraceId,
    string ProviderName,
    string EventName,
    int EventId,
    long EventCount
);

public sealed record EventRow(
    string TraceId,
    long EventIndex,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    long TimestampTicks,
    string ProviderName,
    string EventName,
    int EventId,
    string? ActivityId,
    string? ParentActivityId,
    int? StackId
);

public sealed record PayloadRow(
    string TraceId,
    long EventIndex,
    string ProviderName,
    string EventName,
    string FieldName,
    string? FieldValue
);

internal sealed record Selection(string Provider, string Event, string Field);

public sealed record TraceRow(
    string TraceId,
    DateTime StartUtc,
    long DurationUs,
    int EventsLost,
    bool HasStacks
);

public sealed record HeapRow(int RuntimeId, string RuntimeVersion, bool CanWalkHeap);

public sealed record DiagnosticRow(string Relation, string Message);

public sealed record AllocationRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    string? TypeName,
    long? AllocationAmountBytes,
    int? StackId
);

public sealed record SampleRow(
    string TraceId,
    int ProcessId,
    int ThreadId,
    long TimestampUs,
    int? StackId,
    string? ModuleName,
    string? MethodName
);

public sealed record CollectionRow(
    string TraceId,
    int ProcessId,
    int RuntimeId,
    int CollectionId,
    int Generation,
    string Reason,
    string CollectionType,
    long StartUs,
    long EndUs,
    long DurationUs
);
