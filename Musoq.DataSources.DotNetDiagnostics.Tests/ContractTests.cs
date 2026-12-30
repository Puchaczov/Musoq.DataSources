using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class ContractTests
{
    [TestMethod]
    public void RelationNamesAreUnique()
    {
        var names = new DotNetSchema().GetConstructors().Select(c => c.MethodName).ToArray();
        Assert.AreEqual(37, Relation.All.Length);
        CollectionAssert.AreEquivalent(AnalysisCatalog.All.Select(r => r.Name).ToArray(), names.Distinct().ToArray());
        CollectionAssert.AllItemsAreUnique(AnalysisCatalog.All.Select(r => r.Name).ToArray());
        foreach (var entry in AnalysisCatalog.Entries)
            CollectionAssert.AllItemsAreUnique(entry.Signatures.Select(s => s.Length).ToArray());
    }

    // i = Int32, l = Int64, s = string, t = UTC DateTime, b = bool, d = double.
    [DataTestMethod]
    [DataRow("processes", false, "TraceId:s ProcessId:i ProcessName:s")]
    [DataRow("threads", false, "TraceId:s ProcessId:i ThreadId:i")]
    [DataRow("providers", false, "TraceId:s ProviderName:s EventCount:l")]
    [DataRow("eventTypes", false, "TraceId:s ProviderName:s EventName:s EventId:i EventCount:l")]
    [DataRow(
        "events",
        false,
        "TraceId:s EventIndex:l ProcessId:i ThreadId:i TimestampUs:l TimestampTicks:l ProviderName:s EventName:s EventId:i ActivityId:s? ParentActivityId:s? StackId:i?"
    )]
    [DataRow(
        "eventPayloads",
        false,
        "TraceId:s EventIndex:l ProviderName:s EventName:s FieldName:s FieldValue:s?"
    )]
    [DataRow("stacks", false, "TraceId:s StackId:i FrameCount:i")]
    [DataRow(
        "stackFrames",
        false,
        "TraceId:s StackId:i Depth:i MethodIndex:i? ModuleName:s? MethodName:s? AddressHex:s"
    )]
    [DataRow("methods", false, "TraceId:s MethodIndex:i ModuleName:s? MethodName:s?")]
    [DataRow("modules", false, "TraceId:s ModuleIndex:i ModuleName:s")]
    [DataRow(
        "assemblies",
        false,
        "TraceId:s ProcessId:i TimestampUs:l AssemblyId:l AssemblyName:s EventName:s"
    )]
    [DataRow(
        "jit",
        false,
        "TraceId:s ProcessId:i ThreadId:i ModuleId:l ModuleName:s? MethodName:s StartUs:l EndUs:l DurationUs:l"
    )]
    [DataRow(
        "cpuSamples",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l StackId:i? ModuleName:s? MethodName:s?"
    )]
    [DataRow(
        "threadSamples",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l StackId:i? ModuleName:s? MethodName:s?"
    )]
    [DataRow(
        "gcPauses",
        false,
        "TraceId:s ProcessId:i RuntimeId:i CollectionId:i? Generation:i? Reason:s StartUs:l EndUs:l DurationUs:l"
    )]
    [DataRow(
        "gcHeapStats",
        false,
        "TraceId:s ProcessId:i TimestampUs:l TotalHeapSize:l TotalPromoted:l Generation0Bytes:l Generation1Bytes:l Generation2Bytes:l LargeObjectBytes:l PinnedObjectBytes:l?"
    )]
    [DataRow(
        "finalizers",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l TypeName:s? ObjectAddress:l"
    )]
    [DataRow(
        "counters",
        false,
        "TraceId:s ProcessId:i TimestampUs:l ProviderName:s CounterName:s Mean:d? Increment:d? IntervalSeconds:d? Units:s?"
    )]
    [DataRow(
        "activities",
        false,
        "TraceId:s ProcessId:i ThreadId:i? StartThreadId:i EndThreadId:i ProviderName:s OperationName:s ActivityId:s? ParentActivityId:s? StackId:i? StartUs:l EndUs:l DurationUs:l"
    )]
    [DataRow(
        "contentions",
        false,
        "TraceId:s ProcessId:i ThreadId:i? StartThreadId:i EndThreadId:i ProviderName:s OperationName:s ActivityId:s? ParentActivityId:s? StackId:i? StartUs:l EndUs:l DurationUs:l"
    )]
    [DataRow(
        "waits",
        false,
        "TraceId:s ProcessId:i ThreadId:i? StartThreadId:i EndThreadId:i ProviderName:s OperationName:s ActivityId:s? ParentActivityId:s? StackId:i? StartUs:l EndUs:l DurationUs:l"
    )]
    [DataRow(
        "tasks",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l TaskId:i OriginatingTaskId:i? EventName:s ActivityId:s?"
    )]
    [DataRow(
        "threadPool",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l EventName:s ActiveWorkers:i? NewWorkers:i?"
    )]
    [DataRow(
        "exceptions",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l ExceptionType:s StackId:i? ActivityId:s?"
    )]
    [DataRow("segments", true, "RuntimeId:i StartAddress:l EndAddress:l Kind:s")]
    [DataRow("objects", true, "RuntimeId:i Address:l TypeName:s? SizeBytes:l Generation:s")]
    [DataRow("types", true, "RuntimeId:i TypeName:s? ObjectCount:l TotalBytes:l")]
    [DataRow(
        "references",
        true,
        "RuntimeId:i SourceAddress:l TargetAddress:l ReferenceName:s? IsDependent:b"
    )]
    [DataRow("roots", true, "RuntimeId:i ObjectAddress:l RootKind:s")]
    [DataRow(
        "handles",
        true,
        "RuntimeId:i HandleAddress:l ObjectAddress:l HandleKind:s IsStrong:b DependentAddress:l?"
    )]
    [DataRow(
        "dominators",
        true,
        "RuntimeId:i Address:l ImmediateDominator:l? RetainedBytes:l DominatedObjectCount:i"
    )]
    [DataRow(
        "retentionPath",
        true,
        "RuntimeId:i Address:l TypeName:s? Depth:i ParentAddress:l? ReferenceName:s?"
    )]
    [DataRow("traces", false, "TraceId:s StartUtc:t DurationUs:l EventsLost:i HasStacks:b")]
    [DataRow("diagnostics", false, "Relation:s Message:s")]
    [DataRow("heaps", true, "RuntimeId:i RuntimeVersion:s CanWalkHeap:b")]
    [DataRow(
        "allocations",
        false,
        "TraceId:s ProcessId:i ThreadId:i TimestampUs:l TypeName:s? AllocationAmountBytes:l? StackId:i?"
    )]
    [DataRow(
        "gcCollections",
        false,
        "TraceId:s ProcessId:i RuntimeId:i CollectionId:i Generation:i Reason:s CollectionType:s StartUs:l EndUs:l DurationUs:l"
    )]
    public void ContractAndStorage(string name, bool heap, string signature)
    {
        var schema = new DotNetSchema();
        var r = Relation.Find(name);
        Assert.AreEqual(heap, r.Heap);
        var args = schema.GetRawConstructors(name, null!).Single().ConstructorInfo.Arguments;
        var expected = name switch
        {
            "eventPayloads" => "path provider eventName field",
            "retentionPath" => "path address",
            _ => "path",
        };
        Assert.AreEqual(expected, string.Join(" ", args.Select(a => a.Name)));
        foreach (var a in args)
            Assert.AreEqual(a.Name == "address" ? typeof(long) : typeof(string), a.Type);
        var table = schema.GetTableByName(name, null!);
        var fields = signature.Split(' ');
        Assert.AreEqual(fields.Length, table.Columns.Length);
        var nullable = new System.Reflection.NullabilityInfoContext();
        object?[] values = new object?[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            var parts = fields[i].Split(':');
            var col = table.Columns[i];
            Assert.AreEqual(parts[0], col.ColumnName);
            Assert.AreSame(col, table.GetColumnByName(parts[0]));
            object value = parts[1][0] switch
            {
                'i' => i + 1,
                'l' => 5000000000L + i,
                's' => "λ" + i,
                'd' => 1.25 + i,
                'b' => true,
                't' => new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                _ => throw new FormatException(),
            };
            bool optional = parts[1].EndsWith('?');
            Assert.AreEqual(
                optional,
                nullable.Create(r.Fields[i]).ReadState
                    == System.Reflection.NullabilityState.Nullable
            );
            Assert.AreEqual(
                value.GetType(),
                Nullable.GetUnderlyingType(col.ColumnType) ?? col.ColumnType
            );
            values[i] = value;
        }
        using var db = Store.Temporary(default);
        Assert.IsFalse(db.Rows<object>(r).Any());
        var row = Activator.CreateInstance(r.Row, values)!;
        db.Add(name, row);
        Assert.AreEqual(row, db.Rows<object>(r).Single());
    }

    [DataTestMethod]
    [DataRow("unknown")]
    [DataRow("")]
    [DataRow("traces ")]
    public void UnknownRelationIsRejected(string name) =>
        Assert.ThrowsException<ArgumentException>(() =>
            new DotNetSchema().GetTableByName(name, null!)
        );
}
