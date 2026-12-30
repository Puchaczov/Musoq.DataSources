using Musoq.DataSources.Common;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.Plugins;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Diagnostics;
using Musoq.Schema.Managers;
using Musoq.Schema.Optimization;
using Musoq.Schema.Reflection;

[assembly: Musoq.Schema.Attributes.PluginSchemas("dotnet")]

namespace Musoq.DataSources.DotNetDiagnostics;

/// <summary>Read offline EventPipe traces, managed process dumps and reusable .midx indexes.</summary>
/// <remarks>Direct reads decode the artifact on demand. Build an index for repeated queries.
/// Join trace records by TraceId and process, and heap objects by RuntimeId and address within one dump.
/// Missing providers or lost events can leave incomplete intervals. Check diagnostics before comparing runs.</remarks>
/// <description>Query .nettrace captures or Heap and Full process dumps directly. Use .midx for repeated analysis. Check diagnostics for lost events and unavailable data.</description>
/// <short-description>Inspect recorded .NET performance and memory data.</short-description>
/// <project-url>https://github.com/Puchaczov/Musoq.DataSources</project-url>
public sealed class DotNetSchema : SchemaBase
{
    /// <virtual-constructors>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.processes(string path)</from>
    /// <description>Processes in the trace.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ProcessName" type="string" nullable="false">Name recorded for this process</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.threads(string path)</from>
    /// <description>Recorded thread identities by process.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.providers(string path)</from>
    /// <description>Event totals by provider.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="EventCount" type="long" nullable="false">Number of captured occurrences</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.eventTypes(string path)</from>
    /// <description>Recorded event names and counts by provider.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="EventName" type="string" nullable="false">Recorded name within the provider</column>
    /// <column name="EventId" type="int" nullable="false">Provider-local identifier for the event</column>
    /// <column name="EventCount" type="long" nullable="false">Number of captured occurrences</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.events(string path)</from>
    /// <description>Recorded events without payload values.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="EventIndex" type="long" nullable="false">Event ordinal in this capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="TimestampTicks" type="long" nullable="false">Event wall clock in .NET ticks</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="EventName" type="string" nullable="false">Recorded name within the provider</column>
    /// <column name="EventId" type="int" nullable="false">Provider-local identifier for the event</column>
    /// <column name="ActivityId" type="string?" nullable="true">Recorded correlation identifier</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Related activity when the provider supplies one</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <virtual-param name="provider">Recorded provider</virtual-param>
    /// <virtual-param name="eventName">Recorded eventName</virtual-param>
    /// <virtual-param name="field">Recorded field</virtual-param>
    /// <examples><example>
    /// <from>dotnet.eventPayloads(string path, string provider, string eventName, string field)</from>
    /// <description>An explicitly selected field. Use exact names and include the field when indexing.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="EventIndex" type="long" nullable="false">Event ordinal in this capture</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="EventName" type="string" nullable="false">Recorded name within the provider</column>
    /// <column name="FieldName" type="string" nullable="false">Exact payload key selected by the caller</column>
    /// <column name="FieldValue" type="string?" nullable="true">Selected value rendered as text and potentially sensitive</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.stacks(string path)</from>
    /// <description>Captured stack identifiers and frame counts.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="StackId" type="int" nullable="false">Capture-local stack key</column>
    /// <column name="FrameCount" type="int" nullable="false">Number of frames observed in this stack</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.stackFrames(string path)</from>
    /// <description>Join on TraceId and StackId. Depth zero is the sampled leaf.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="StackId" type="int" nullable="false">Capture-local stack key</column>
    /// <column name="Depth" type="int" nullable="false">Zero-based depth</column>
    /// <column name="MethodIndex" type="int?" nullable="true">Trace-local join key for methods</column>
    /// <column name="ModuleName" type="string?" nullable="true">Recorded module containing the code</column>
    /// <column name="MethodName" type="string?" nullable="true">Resolved method label when available</column>
    /// <column name="AddressHex" type="string" nullable="false">Instruction address in hexadecimal</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.methods(string path)</from>
    /// <description>Resolved methods observed on stacks.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="MethodIndex" type="int" nullable="false">Trace-local join key for methods</column>
    /// <column name="ModuleName" type="string?" nullable="true">Recorded module containing the code</column>
    /// <column name="MethodName" type="string?" nullable="true">Resolved method label when available</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.modules(string path)</from>
    /// <description>Module names from the trace catalog.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ModuleIndex" type="int" nullable="false">Trace-local module key</column>
    /// <column name="ModuleName" type="string" nullable="false">Recorded module containing the code</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.assemblies(string path)</from>
    /// <description>Assembly load and unload events.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="AssemblyId" type="long" nullable="false">Runtime assembly identifier within this process</column>
    /// <column name="AssemblyName" type="string" nullable="false">Identity reported by the assembly loader</column>
    /// <column name="EventName" type="string" nullable="false">Recorded name within the provider</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.jit(string path)</from>
    /// <description>Matched JIT start and method load events.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="ModuleId" type="long" nullable="false">Runtime module identifier within this process</column>
    /// <column name="ModuleName" type="string?" nullable="true">Recorded module containing the code</column>
    /// <column name="MethodName" type="string" nullable="false">Resolved method label when available</column>
    /// <column name="StartUs" type="long" nullable="false">Inclusive start in microseconds from capture origin</column>
    /// <column name="EndUs" type="long" nullable="false">Exclusive end in microseconds from capture origin</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.cpuSamples(string path)</from>
    /// <description>Kernel profile events only. Standard EventPipe thread sampling does not supply these.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// <column name="ModuleName" type="string?" nullable="true">Recorded module containing the code</column>
    /// <column name="MethodName" type="string?" nullable="true">Resolved method label when available</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.gcPauses(string path)</from>
    /// <description>GC suspension request to runtime restart. Use these intervals for pause overlap and gcCollections for concurrent work.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="CollectionId" type="int?" nullable="true">Collection sequence within the runtime</column>
    /// <column name="Generation" type="int?" nullable="true">GC generation or heap classification</column>
    /// <column name="Reason" type="string" nullable="false">Runtime trigger for this collection</column>
    /// <column name="StartUs" type="long" nullable="false">Inclusive start in microseconds from capture origin</column>
    /// <column name="EndUs" type="long" nullable="false">Exclusive end in microseconds from capture origin</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.gcHeapStats(string path)</from>
    /// <description>Heap size observations from GC statistics.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="TotalHeapSize" type="long" nullable="false">Heap size reported by the GC in bytes</column>
    /// <column name="TotalPromoted" type="long" nullable="false">Bytes promoted according to the GC</column>
    /// <column name="Generation0Bytes" type="long" nullable="false">Reported generation zero size in bytes</column>
    /// <column name="Generation1Bytes" type="long" nullable="false">Reported generation one size in bytes</column>
    /// <column name="Generation2Bytes" type="long" nullable="false">Reported generation two size in bytes</column>
    /// <column name="LargeObjectBytes" type="long" nullable="false">Reported large object heap size in bytes</column>
    /// <column name="PinnedObjectBytes" type="long?" nullable="true">Reported pinned object heap size in bytes</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.finalizers(string path)</from>
    /// <description>Individual finalization events.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="TypeName" type="string?" nullable="true">Managed type label when available</column>
    /// <column name="ObjectAddress" type="long" nullable="false">Address of the referenced managed object</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.counters(string path)</from>
    /// <description>Recorded EventCounters with mean and increment fields.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="CounterName" type="string" nullable="false">Counter identifier within its provider</column>
    /// <column name="Mean" type="double?" nullable="true">Mean over the counter interval when available</column>
    /// <column name="Increment" type="double?" nullable="true">Increment over the counter interval when available</column>
    /// <column name="IntervalSeconds" type="double?" nullable="true">Duration of the reporting interval in seconds</column>
    /// <column name="Units" type="string?" nullable="true">Display units supplied by the counter</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.activities(string path)</from>
    /// <description>Paired application Start and Stop events with activity IDs.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int?" nullable="true">Recorded thread ID when attributable</column>
    /// <column name="StartThreadId" type="int" nullable="false">Thread that opened the interval</column>
    /// <column name="EndThreadId" type="int" nullable="false">Thread that closed the interval</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="OperationName" type="string" nullable="false">Name of the paired operation</column>
    /// <column name="ActivityId" type="string?" nullable="true">Recorded correlation identifier</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Related activity when the provider supplies one</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// <column name="StartUs" type="long" nullable="false">Inclusive start in microseconds from capture origin</column>
    /// <column name="EndUs" type="long" nullable="false">Exclusive end in microseconds from capture origin</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.contentions(string path)</from>
    /// <description>Runtime lock contention intervals.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int?" nullable="true">Recorded thread ID when attributable</column>
    /// <column name="StartThreadId" type="int" nullable="false">Thread that opened the interval</column>
    /// <column name="EndThreadId" type="int" nullable="false">Thread that closed the interval</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="OperationName" type="string" nullable="false">Name of the paired operation</column>
    /// <column name="ActivityId" type="string?" nullable="true">Recorded correlation identifier</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Related activity when the provider supplies one</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// <column name="StartUs" type="long" nullable="false">Inclusive start in microseconds from capture origin</column>
    /// <column name="EndUs" type="long" nullable="false">Exclusive end in microseconds from capture origin</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.waits(string path)</from>
    /// <description>Explicit wait handle intervals.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int?" nullable="true">Recorded thread ID when attributable</column>
    /// <column name="StartThreadId" type="int" nullable="false">Thread that opened the interval</column>
    /// <column name="EndThreadId" type="int" nullable="false">Thread that closed the interval</column>
    /// <column name="ProviderName" type="string" nullable="false">Event source used to select payloads</column>
    /// <column name="OperationName" type="string" nullable="false">Name of the paired operation</column>
    /// <column name="ActivityId" type="string?" nullable="true">Recorded correlation identifier</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Related activity when the provider supplies one</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// <column name="StartUs" type="long" nullable="false">Inclusive start in microseconds from capture origin</column>
    /// <column name="EndUs" type="long" nullable="false">Exclusive end in microseconds from capture origin</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.tasks(string path)</from>
    /// <description>Recorded Task Parallel Library events.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="TaskId" type="int" nullable="false">Task identifier within the process</column>
    /// <column name="OriginatingTaskId" type="int?" nullable="true">Task that initiated this operation when known</column>
    /// <column name="EventName" type="string" nullable="false">Recorded name within the provider</column>
    /// <column name="ActivityId" type="string?" nullable="true">Recorded correlation identifier</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.threadPool(string path)</from>
    /// <description>Thread pool worker and adjustment observations.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="EventName" type="string" nullable="false">Recorded name within the provider</column>
    /// <column name="ActiveWorkers" type="int?" nullable="true">Worker count reported by the event</column>
    /// <column name="NewWorkers" type="int?" nullable="true">Worker count requested by the adjustment</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.exceptions(string path)</from>
    /// <description>Recorded throws without exception messages.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="ExceptionType" type="string" nullable="false">Managed type of the thrown exception</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// <column name="ActivityId" type="string?" nullable="true">Recorded correlation identifier</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.segments(string path)</from>
    /// <description>Managed heap segment address ranges.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="StartAddress" type="long" nullable="false">First address of the segment</column>
    /// <column name="EndAddress" type="long" nullable="false">Upper boundary of the segment</column>
    /// <column name="Kind" type="string" nullable="false">GC segment classification</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.objects(string path)</from>
    /// <description>Managed objects excluding free space.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="Address" type="long" nullable="false">Object address scoped to this dump and runtime</column>
    /// <column name="TypeName" type="string?" nullable="true">Managed type label when available</column>
    /// <column name="SizeBytes" type="long" nullable="false">Shallow size in bytes</column>
    /// <column name="Generation" type="string" nullable="false">GC generation or heap classification</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.types(string path)</from>
    /// <description>Shallow size totals by runtime and type name.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="TypeName" type="string?" nullable="true">Managed type label when available</column>
    /// <column name="ObjectCount" type="long" nullable="false">Objects of this type</column>
    /// <column name="TotalBytes" type="long" nullable="false">Sum of shallow object sizes in bytes</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.references(string path)</from>
    /// <description>Managed references including conditional edges from dependent handles.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="SourceAddress" type="long" nullable="false">Address of the referencing object</column>
    /// <column name="TargetAddress" type="long" nullable="false">Address of the referenced object</column>
    /// <column name="ReferenceName" type="string?" nullable="true">Field name or reference description when available</column>
    /// <column name="IsDependent" type="bool" nullable="false">True for conditional dependent handle edges</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.roots(string path)</from>
    /// <description>GC roots including strong handles and stack roots.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="ObjectAddress" type="long" nullable="false">Address of the referenced managed object</column>
    /// <column name="RootKind" type="string" nullable="false">GC root classification</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.handles(string path)</from>
    /// <description>Handle kinds and strength.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="HandleAddress" type="long" nullable="false">Location of the runtime handle</column>
    /// <column name="ObjectAddress" type="long" nullable="false">Address of the referenced managed object</column>
    /// <column name="HandleKind" type="string" nullable="false">Classification assigned by the runtime</column>
    /// <column name="IsStrong" type="bool" nullable="false">Whether the runtime treats the handle as strong</column>
    /// <column name="DependentAddress" type="long?" nullable="true">Secondary object of a dependent handle when available</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.dominators(string path)</from>
    /// <description>Exclusive retained subtrees including each reachable owner. Nested owners overlap, so summing their bytes double counts descendants.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="Address" type="long" nullable="false">Object address scoped to this dump and runtime</column>
    /// <column name="ImmediateDominator" type="long?" nullable="true">Parent address or null for a top-level owner</column>
    /// <column name="RetainedBytes" type="long" nullable="false">Subtree size in bytes including the owner</column>
    /// <column name="DominatedObjectCount" type="int" nullable="false">Reachable subtree count including the owner</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <virtual-param name="address">Recorded address</virtual-param>
    /// <examples><example>
    /// <from>dotnet.retentionPath(string path, long address)</from>
    /// <description>Up to 1024 nodes on a shortest root path to the given object.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="Address" type="long" nullable="false">Object address scoped to this dump and runtime</column>
    /// <column name="TypeName" type="string?" nullable="true">Managed type label when available</column>
    /// <column name="Depth" type="int" nullable="false">Zero-based depth</column>
    /// <column name="ParentAddress" type="long?" nullable="true">Previous object toward the root or null at the root</column>
    /// <column name="ReferenceName" type="string?" nullable="true">Field name or reference description when available</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.traces(string path)</from>
    /// <description>Capture origin, duration, event loss and stack availability.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="StartUtc" type="DateTime" nullable="false">UTC origin for relative timestamps</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// <column name="EventsLost" type="int" nullable="false">Reported loss count indicating incomplete observations</column>
    /// <column name="HasStacks" type="bool" nullable="false">Whether stack data was recorded</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Diagnostic artifact or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.diagnostics(string path)</from>
    /// <description>Capture limitations and incomplete data warnings.</description>
    /// <columns>
    /// <column name="Relation" type="string" nullable="false">Affected diagnostic table or scope</column>
    /// <column name="Message" type="string" nullable="false">Explanation of missing or incomplete data</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Managed dump or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.heaps(string path)</from>
    /// <description>CLR instances and heap walk availability.</description>
    /// <columns>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="RuntimeVersion" type="string" nullable="false">CLR version reported by this dump</column>
    /// <column name="CanWalkHeap" type="bool" nullable="false">Whether the runtime permits managed object enumeration</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.allocations(string path)</from>
    /// <description>Allocation ticks estimate allocated bytes. Join stackFrames on TraceId and StackId for attribution.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="TypeName" type="string?" nullable="true">Managed type label when available</column>
    /// <column name="AllocationAmountBytes" type="long?" nullable="true">Estimated allocation tick bytes</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.threadSamples(string path)</from>
    /// <description>Sampled thread stacks including blocked threads. Counts estimate sampling frequency, not CPU duration.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="ThreadId" type="int" nullable="false">Recorded thread ID when attributable</column>
    /// <column name="TimestampUs" type="long" nullable="false">Microseconds since capture start</column>
    /// <column name="StackId" type="int?" nullable="true">Capture-local stack key</column>
    /// <column name="ModuleName" type="string?" nullable="true">Recorded module containing the code</column>
    /// <column name="MethodName" type="string?" nullable="true">Resolved method label when available</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">EventPipe trace or index path</virtual-param>
    /// <examples><example>
    /// <from>dotnet.gcCollections(string path)</from>
    /// <description>GC start and stop intervals including concurrent collection time.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">SHA-256 of the source capture</column>
    /// <column name="ProcessId" type="int" nullable="false">OS process identifier scoped to TraceId</column>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime identifier within the artifact</column>
    /// <column name="CollectionId" type="int" nullable="false">Collection sequence within the runtime</column>
    /// <column name="Generation" type="int" nullable="false">GC generation or heap classification</column>
    /// <column name="Reason" type="string" nullable="false">Runtime trigger for this collection</column>
    /// <column name="CollectionType" type="string" nullable="false">Runtime classification including background collections</column>
    /// <column name="StartUs" type="long" nullable="false">Inclusive start in microseconds from capture origin</column>
    /// <column name="EndUs" type="long" nullable="false">Exclusive end in microseconds from capture origin</column>
    /// <column name="DurationUs" type="long" nullable="false">Elapsed microseconds</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.captureQuality(string path)</from>
    /// <description>Check loss, retention and resolved leaf coverage before interpreting samples.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// <column name="Observations" type="long?" nullable="true">Observations.</column>
    /// <column name="CoveragePercent" type="double?" nullable="true">Coverage percent.</column>
    /// <column name="MissingStacks" type="long?" nullable="true">Missing stacks.</column>
    /// <column name="UnresolvedFrames" type="long?" nullable="true">Unresolved frames.</column>
    /// <column name="EventsLost" type="int?" nullable="true">Events lost.</column>
    /// <column name="Recommendation" type="string" nullable="false">Recommendation.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.measurements(string path)</from>
    /// <description>Inspect retained relations, observed providers and selected payload fields.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="EventName" type="string?" nullable="true">Event name.</column>
    /// <column name="FieldName" type="string?" nullable="true">Field name.</column>
    /// <column name="Observations" type="long?" nullable="true">Observations.</column>
    /// <column name="Retained" type="bool" nullable="false">Retained.</column>
    /// <column name="MarkerEventsOnly" type="bool" nullable="false">Marker events only.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.hotspots(string path)</from>
    /// <description>Sample percentages by process and measurement. Null methods include unresolved frames.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="ExclusiveSamples" type="long" nullable="false">Exclusive samples.</column>
    /// <column name="InclusiveSamples" type="long" nullable="false">Inclusive samples.</column>
    /// <column name="TotalSamples" type="long" nullable="false">Total samples.</column>
    /// <column name="ExclusivePercent" type="double" nullable="false">Exclusive percent.</column>
    /// <column name="InclusivePercent" type="double" nullable="false">Inclusive percent.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.hotspots(string path, int processId, long startUs, long endUs)</from>
    /// <description>Sample percentages by process and measurement. Null methods include unresolved frames.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="ExclusiveSamples" type="long" nullable="false">Exclusive samples.</column>
    /// <column name="InclusiveSamples" type="long" nullable="false">Inclusive samples.</column>
    /// <column name="TotalSamples" type="long" nullable="false">Total samples.</column>
    /// <column name="ExclusivePercent" type="double" nullable="false">Exclusive percent.</column>
    /// <column name="InclusivePercent" type="double" nullable="false">Inclusive percent.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="method">Qualified name or unambiguous method fragment</virtual-param>
    /// <examples><example>
    /// <from>dotnet.callers(string path, string method)</from>
    /// <description>Immediate callers by case-sensitive callee substring. Count each edge once per sample.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="CallerModule" type="string?" nullable="true">Caller module.</column>
    /// <column name="Caller" type="string?" nullable="true">Caller.</column>
    /// <column name="CalleeModule" type="string?" nullable="true">Callee module.</column>
    /// <column name="Callee" type="string?" nullable="true">Callee.</column>
    /// <column name="Samples" type="long" nullable="false">Samples.</column>
    /// <column name="PercentOfCallee" type="double" nullable="false">Percent of callee.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="method">Qualified name or unambiguous method fragment</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.callers(string path, string method, int processId, long startUs, long endUs)</from>
    /// <description>Immediate callers by case-sensitive callee substring. Count each edge once per sample.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="CallerModule" type="string?" nullable="true">Caller module.</column>
    /// <column name="Caller" type="string?" nullable="true">Caller.</column>
    /// <column name="CalleeModule" type="string?" nullable="true">Callee module.</column>
    /// <column name="Callee" type="string?" nullable="true">Callee.</column>
    /// <column name="Samples" type="long" nullable="false">Samples.</column>
    /// <column name="PercentOfCallee" type="double" nullable="false">Percent of callee.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="method">Qualified name or unambiguous method fragment</virtual-param>
    /// <examples><example>
    /// <from>dotnet.callees(string path, string method)</from>
    /// <description>Immediate callees by case-sensitive caller substring.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="CallerModule" type="string?" nullable="true">Caller module.</column>
    /// <column name="Caller" type="string?" nullable="true">Caller.</column>
    /// <column name="CalleeModule" type="string?" nullable="true">Callee module.</column>
    /// <column name="Callee" type="string?" nullable="true">Callee.</column>
    /// <column name="Samples" type="long" nullable="false">Samples.</column>
    /// <column name="PercentOfCaller" type="double" nullable="false">Percent of caller.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="method">Qualified name or unambiguous method fragment</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.callees(string path, string method, int processId, long startUs, long endUs)</from>
    /// <description>Immediate callees by case-sensitive caller substring.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="CallerModule" type="string?" nullable="true">Caller module.</column>
    /// <column name="Caller" type="string?" nullable="true">Caller.</column>
    /// <column name="CalleeModule" type="string?" nullable="true">Callee module.</column>
    /// <column name="Callee" type="string?" nullable="true">Callee.</column>
    /// <column name="Samples" type="long" nullable="false">Samples.</column>
    /// <column name="PercentOfCaller" type="double" nullable="false">Percent of caller.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.callTree(string path)</from>
    /// <description>Root-first paths preserving recursive calls. Node ids are local to the result and measurement.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="NodeId" type="long" nullable="false">Node id.</column>
    /// <column name="ParentId" type="long?" nullable="true">Parent id.</column>
    /// <column name="Depth" type="int" nullable="false">Depth.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="InclusiveSamples" type="long" nullable="false">Inclusive samples.</column>
    /// <column name="ExclusiveSamples" type="long" nullable="false">Exclusive samples.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.callTree(string path, int processId, long startUs, long endUs)</from>
    /// <description>Root-first paths preserving recursive calls. Node ids are local to the result and measurement.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="NodeId" type="long" nullable="false">Node id.</column>
    /// <column name="ParentId" type="long?" nullable="true">Parent id.</column>
    /// <column name="Depth" type="int" nullable="false">Depth.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="InclusiveSamples" type="long" nullable="false">Inclusive samples.</column>
    /// <column name="ExclusiveSamples" type="long" nullable="false">Exclusive samples.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.foldedStacks(string path)</from>
    /// <description>Root-first semicolon-separated stacks for external rendering.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Path" type="string" nullable="false">Path.</column>
    /// <column name="Samples" type="long" nullable="false">Samples.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.foldedStacks(string path, int processId, long startUs, long endUs)</from>
    /// <description>Root-first semicolon-separated stacks for external rendering.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Path" type="string" nullable="false">Path.</column>
    /// <column name="Samples" type="long" nullable="false">Samples.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.allocationSummary(string path)</from>
    /// <description>Sampled allocation rates and recorded large object ticks. Unknown amounts are excluded from sums.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="AllocationTicks" type="long" nullable="false">Allocation ticks.</column>
    /// <column name="SampledBytes" type="long?" nullable="true">Sampled bytes.</column>
    /// <column name="SampledBytesPerSecond" type="double?" nullable="true">Sampled bytes per second.</column>
    /// <column name="LargeObjectTicks" type="long?" nullable="true">Large object ticks.</column>
    /// <column name="LargeObjectSampledBytes" type="long?" nullable="true">Large object sampled bytes.</column>
    /// <column name="UnknownAmounts" type="long" nullable="false">Unknown amounts.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.allocationSummary(string path, int processId, long startUs, long endUs)</from>
    /// <description>Sampled allocation rates and recorded large object ticks. Unknown amounts are excluded from sums.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="AllocationTicks" type="long" nullable="false">Allocation ticks.</column>
    /// <column name="SampledBytes" type="long?" nullable="true">Sampled bytes.</column>
    /// <column name="SampledBytesPerSecond" type="double?" nullable="true">Sampled bytes per second.</column>
    /// <column name="LargeObjectTicks" type="long?" nullable="true">Large object ticks.</column>
    /// <column name="LargeObjectSampledBytes" type="long?" nullable="true">Large object sampled bytes.</column>
    /// <column name="UnknownAmounts" type="long" nullable="false">Unknown amounts.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.allocationHotspots(string path)</from>
    /// <description>Sampled bytes by leaf method and type. Unresolved stacks remain in the denominator.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="AllocationTicks" type="long" nullable="false">Allocation ticks.</column>
    /// <column name="SampledBytes" type="long?" nullable="true">Sampled bytes.</column>
    /// <column name="PercentOfSampledBytes" type="double?" nullable="true">Percent of sampled bytes.</column>
    /// <column name="LargeObjectTicks" type="long?" nullable="true">Large object ticks.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.allocationHotspots(string path, int processId, long startUs, long endUs)</from>
    /// <description>Sampled bytes by leaf method and type. Unresolved stacks remain in the denominator.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="AllocationTicks" type="long" nullable="false">Allocation ticks.</column>
    /// <column name="SampledBytes" type="long?" nullable="true">Sampled bytes.</column>
    /// <column name="PercentOfSampledBytes" type="double?" nullable="true">Percent of sampled bytes.</column>
    /// <column name="LargeObjectTicks" type="long?" nullable="true">Large object ticks.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.gcSummary(string path)</from>
    /// <description>Collections starting in scope and clipped suspension intervals. Nearest-rank percentiles use individual pauses.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Gen0Collections" type="long?" nullable="true">Gen0collections.</column>
    /// <column name="Gen1Collections" type="long?" nullable="true">Gen1collections.</column>
    /// <column name="Gen2Collections" type="long?" nullable="true">Gen2collections.</column>
    /// <column name="PauseCount" type="long?" nullable="true">Pause count.</column>
    /// <column name="SuspensionUs" type="long?" nullable="true">Suspension in microseconds.</column>
    /// <column name="P50PauseUs" type="long?" nullable="true">P50pause in microseconds.</column>
    /// <column name="P95PauseUs" type="long?" nullable="true">P95pause in microseconds.</column>
    /// <column name="MaxPauseUs" type="long?" nullable="true">Max pause in microseconds.</column>
    /// <column name="SuspensionPercent" type="double?" nullable="true">Suspension percent.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.gcSummary(string path, int processId, long startUs, long endUs)</from>
    /// <description>Collections starting in scope and clipped suspension intervals. Nearest-rank percentiles use individual pauses.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Gen0Collections" type="long?" nullable="true">Gen0collections.</column>
    /// <column name="Gen1Collections" type="long?" nullable="true">Gen1collections.</column>
    /// <column name="Gen2Collections" type="long?" nullable="true">Gen2collections.</column>
    /// <column name="PauseCount" type="long?" nullable="true">Pause count.</column>
    /// <column name="SuspensionUs" type="long?" nullable="true">Suspension in microseconds.</column>
    /// <column name="P50PauseUs" type="long?" nullable="true">P50pause in microseconds.</column>
    /// <column name="P95PauseUs" type="long?" nullable="true">P95pause in microseconds.</column>
    /// <column name="MaxPauseUs" type="long?" nullable="true">Max pause in microseconds.</column>
    /// <column name="SuspensionPercent" type="double?" nullable="true">Suspension percent.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.executionWindows(string path)</from>
    /// <description>Paired application activities clipped to the selected interval. Check capture quality for excluded orphans.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ProviderName" type="string" nullable="false">Provider name.</column>
    /// <column name="OperationName" type="string" nullable="false">Operation name.</column>
    /// <column name="ActivityId" type="string?" nullable="true">Activity id.</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Parent activity id.</column>
    /// <column name="StartThreadId" type="int?" nullable="true">Start thread id.</column>
    /// <column name="EndThreadId" type="int?" nullable="true">End thread id.</column>
    /// <column name="StartUs" type="long?" nullable="true">Start in microseconds.</column>
    /// <column name="EndUs" type="long?" nullable="true">End in microseconds.</column>
    /// <column name="DurationUs" type="long?" nullable="true">Duration in microseconds.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.executionWindows(string path, int processId, long startUs, long endUs)</from>
    /// <description>Paired application activities clipped to the selected interval. Check capture quality for excluded orphans.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ProviderName" type="string" nullable="false">Provider name.</column>
    /// <column name="OperationName" type="string" nullable="false">Operation name.</column>
    /// <column name="ActivityId" type="string?" nullable="true">Activity id.</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Parent activity id.</column>
    /// <column name="StartThreadId" type="int?" nullable="true">Start thread id.</column>
    /// <column name="EndThreadId" type="int?" nullable="true">End thread id.</column>
    /// <column name="StartUs" type="long?" nullable="true">Start in microseconds.</column>
    /// <column name="EndUs" type="long?" nullable="true">End in microseconds.</column>
    /// <column name="DurationUs" type="long?" nullable="true">Duration in microseconds.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="provider">Scope by provider</virtual-param>
    /// <virtual-param name="operation">Scope by operation</virtual-param>
    /// <virtual-param name="field">Scope by field</virtual-param>
    /// <examples><example>
    /// <from>dotnet.markerWindows(string path, string provider, string operation, string field)</from>
    /// <description>Correlate selected Start and Stop payloads across threads by explicit key. Ambiguous pairs have no duration.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ProviderName" type="string" nullable="false">Provider name.</column>
    /// <column name="OperationName" type="string" nullable="false">Operation name.</column>
    /// <column name="ActivityId" type="string?" nullable="true">Activity id.</column>
    /// <column name="ParentActivityId" type="string?" nullable="true">Parent activity id.</column>
    /// <column name="StartThreadId" type="int?" nullable="true">Start thread id.</column>
    /// <column name="EndThreadId" type="int?" nullable="true">End thread id.</column>
    /// <column name="StartUs" type="long?" nullable="true">Start in microseconds.</column>
    /// <column name="EndUs" type="long?" nullable="true">End in microseconds.</column>
    /// <column name="DurationUs" type="long?" nullable="true">Duration in microseconds.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.contentionHotspots(string path)</from>
    /// <description>Summed lock contention per start thread and leaf in the selected window.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="Occurrences" type="long" nullable="false">Occurrences.</column>
    /// <column name="TotalUs" type="long" nullable="false">Total in microseconds.</column>
    /// <column name="MaxUs" type="long" nullable="false">Max in microseconds.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.contentionHotspots(string path, int processId, long startUs, long endUs)</from>
    /// <description>Summed lock contention per start thread and leaf in the selected window.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="Occurrences" type="long" nullable="false">Occurrences.</column>
    /// <column name="TotalUs" type="long" nullable="false">Total in microseconds.</column>
    /// <column name="MaxUs" type="long" nullable="false">Max in microseconds.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.waitSummary(string path)</from>
    /// <description>Summed runtime waits per start thread and leaf.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="Occurrences" type="long" nullable="false">Occurrences.</column>
    /// <column name="TotalUs" type="long" nullable="false">Total in microseconds.</column>
    /// <column name="MaxUs" type="long" nullable="false">Max in microseconds.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.waitSummary(string path, int processId, long startUs, long endUs)</from>
    /// <description>Summed runtime waits per start thread and leaf.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="Occurrences" type="long" nullable="false">Occurrences.</column>
    /// <column name="TotalUs" type="long" nullable="false">Total in microseconds.</column>
    /// <column name="MaxUs" type="long" nullable="false">Max in microseconds.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.threadSummary(string path)</from>
    /// <description>Observed samples, runtime events and blocking time per thread.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Observations" type="long" nullable="false">Observations.</column>
    /// <column name="TotalUs" type="long?" nullable="true">Total in microseconds.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.threadSummary(string path, int processId, long startUs, long endUs)</from>
    /// <description>Observed samples, runtime events and blocking time per thread.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Observations" type="long" nullable="false">Observations.</column>
    /// <column name="TotalUs" type="long?" nullable="true">Total in microseconds.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="bucketUs">Scope by bucketUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.timeline(string path, long bucketUs)</from>
    /// <description>Event and interval start counts in trace-aligned buckets of the specified width in microseconds.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="StartUs" type="long" nullable="false">Start in microseconds.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Observations" type="long" nullable="false">Observations.</column>
    /// <column name="SampledBytes" type="long?" nullable="true">Sampled bytes.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="bucketUs">Scope by bucketUs</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.timeline(string path, long bucketUs, int processId, long startUs, long endUs)</from>
    /// <description>Event and interval start counts in trace-aligned buckets of the specified width in microseconds.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="StartUs" type="long" nullable="false">Start in microseconds.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="Observations" type="long" nullable="false">Observations.</column>
    /// <column name="SampledBytes" type="long?" nullable="true">Sampled bytes.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.jitEvents(string path)</from>
    /// <description>Completed JIT intervals selected by start. Older full indexes expose nullable version details.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="ModuleId" type="long" nullable="false">Module id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string" nullable="false">Method name.</column>
    /// <column name="StartUs" type="long" nullable="false">Start in microseconds.</column>
    /// <column name="EndUs" type="long" nullable="false">End in microseconds.</column>
    /// <column name="DurationUs" type="long" nullable="false">Duration in microseconds.</column>
    /// <column name="RuntimeId" type="int?" nullable="true">Runtime id.</column>
    /// <column name="MethodId" type="long?" nullable="true">Method id.</column>
    /// <column name="ReJitId" type="long?" nullable="true">Re jit id.</column>
    /// <column name="MethodToken" type="int?" nullable="true">Method token.</column>
    /// <column name="NativeCodeBytes" type="int?" nullable="true">Native code bytes.</column>
    /// <column name="OptimizationTier" type="string?" nullable="true">Optimization tier.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.jitEvents(string path, int processId, long startUs, long endUs)</from>
    /// <description>Completed JIT intervals selected by start. Older full indexes expose nullable version details.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="ModuleId" type="long" nullable="false">Module id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string" nullable="false">Method name.</column>
    /// <column name="StartUs" type="long" nullable="false">Start in microseconds.</column>
    /// <column name="EndUs" type="long" nullable="false">End in microseconds.</column>
    /// <column name="DurationUs" type="long" nullable="false">Duration in microseconds.</column>
    /// <column name="RuntimeId" type="int?" nullable="true">Runtime id.</column>
    /// <column name="MethodId" type="long?" nullable="true">Method id.</column>
    /// <column name="ReJitId" type="long?" nullable="true">Re jit id.</column>
    /// <column name="MethodToken" type="int?" nullable="true">Method token.</column>
    /// <column name="NativeCodeBytes" type="int?" nullable="true">Native code bytes.</column>
    /// <column name="OptimizationTier" type="string?" nullable="true">Optimization tier.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.jitSummary(string path)</from>
    /// <description>Compiled methods grouped by runtime, method identity and recorded tier.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="RuntimeId" type="int?" nullable="true">Runtime id.</column>
    /// <column name="ModuleId" type="long" nullable="false">Module id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodId" type="long?" nullable="true">Method id.</column>
    /// <column name="MethodName" type="string" nullable="false">Method name.</column>
    /// <column name="OptimizationTier" type="string?" nullable="true">Optimization tier.</column>
    /// <column name="CompilationCount" type="long" nullable="false">Compilation count.</column>
    /// <column name="TotalJitUs" type="long" nullable="false">Total jit in microseconds.</column>
    /// <column name="NativeCodeBytes" type="long?" nullable="true">Native code bytes.</column>
    /// <column name="ReJitCount" type="long?" nullable="true">Re jit count.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.jitSummary(string path, int processId, long startUs, long endUs)</from>
    /// <description>Compiled methods grouped by runtime, method identity and recorded tier.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="RuntimeId" type="int?" nullable="true">Runtime id.</column>
    /// <column name="ModuleId" type="long" nullable="false">Module id.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodId" type="long?" nullable="true">Method id.</column>
    /// <column name="MethodName" type="string" nullable="false">Method name.</column>
    /// <column name="OptimizationTier" type="string?" nullable="true">Optimization tier.</column>
    /// <column name="CompilationCount" type="long" nullable="false">Compilation count.</column>
    /// <column name="TotalJitUs" type="long" nullable="false">Total jit in microseconds.</column>
    /// <column name="NativeCodeBytes" type="long?" nullable="true">Native code bytes.</column>
    /// <column name="ReJitCount" type="long?" nullable="true">Re jit count.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.methodVersions(string path)</from>
    /// <description>Recorded load and rundown events. Instrumentation alone cannot establish dynamic PGO use.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime id.</column>
    /// <column name="ModuleId" type="long" nullable="false">Module id.</column>
    /// <column name="MethodId" type="long" nullable="false">Method id.</column>
    /// <column name="ReJitId" type="long" nullable="false">Re jit id.</column>
    /// <column name="MethodToken" type="int" nullable="false">Method token.</column>
    /// <column name="MethodName" type="string" nullable="false">Method name.</column>
    /// <column name="TimestampUs" type="long" nullable="false">Timestamp in microseconds.</column>
    /// <column name="EventName" type="string" nullable="false">Event name.</column>
    /// <column name="OptimizationTier" type="string?" nullable="true">Optimization tier.</column>
    /// <column name="NativeCodeBytes" type="int" nullable="false">Native code bytes.</column>
    /// <column name="AddressHex" type="string" nullable="false">Address hex.</column>
    /// <column name="IsReadyToRun" type="bool?" nullable="true">Is ready to run.</column>
    /// <column name="IsOsr" type="bool?" nullable="true">Is osr.</column>
    /// <column name="IsInstrumented" type="bool?" nullable="true">Is instrumented.</column>
    /// <column name="DynamicPgo" type="bool?" nullable="true">Dynamic pgo.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.methodVersions(string path, int processId, long startUs, long endUs)</from>
    /// <description>Recorded load and rundown events. Instrumentation alone cannot establish dynamic PGO use.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime id.</column>
    /// <column name="ModuleId" type="long" nullable="false">Module id.</column>
    /// <column name="MethodId" type="long" nullable="false">Method id.</column>
    /// <column name="ReJitId" type="long" nullable="false">Re jit id.</column>
    /// <column name="MethodToken" type="int" nullable="false">Method token.</column>
    /// <column name="MethodName" type="string" nullable="false">Method name.</column>
    /// <column name="TimestampUs" type="long" nullable="false">Timestamp in microseconds.</column>
    /// <column name="EventName" type="string" nullable="false">Event name.</column>
    /// <column name="OptimizationTier" type="string?" nullable="true">Optimization tier.</column>
    /// <column name="NativeCodeBytes" type="int" nullable="false">Native code bytes.</column>
    /// <column name="AddressHex" type="string" nullable="false">Address hex.</column>
    /// <column name="IsReadyToRun" type="bool?" nullable="true">Is ready to run.</column>
    /// <column name="IsOsr" type="bool?" nullable="true">Is osr.</column>
    /// <column name="IsInstrumented" type="bool?" nullable="true">Is instrumented.</column>
    /// <column name="DynamicPgo" type="bool?" nullable="true">Dynamic pgo.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.inliningDecisions(string path)</from>
    /// <description>Recorded inlining outcomes and reasons. Requires runtime inlining events.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="TimestampUs" type="long" nullable="false">Timestamp in microseconds.</column>
    /// <column name="Inliner" type="string" nullable="false">Inliner.</column>
    /// <column name="Inlinee" type="string" nullable="false">Inlinee.</column>
    /// <column name="Succeeded" type="bool" nullable="false">Succeeded.</column>
    /// <column name="FailureReason" type="string?" nullable="true">Failure reason.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.inliningDecisions(string path, int processId, long startUs, long endUs)</from>
    /// <description>Recorded inlining outcomes and reasons. Requires runtime inlining events.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="RuntimeId" type="int" nullable="false">Runtime id.</column>
    /// <column name="ThreadId" type="int" nullable="false">Thread id.</column>
    /// <column name="TimestampUs" type="long" nullable="false">Timestamp in microseconds.</column>
    /// <column name="Inliner" type="string" nullable="false">Inliner.</column>
    /// <column name="Inlinee" type="string" nullable="false">Inlinee.</column>
    /// <column name="Succeeded" type="bool" nullable="false">Succeeded.</column>
    /// <column name="FailureReason" type="string?" nullable="true">Failure reason.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="assembly" kind="path" relative-to="invocation-directory">Local PE assembly</virtual-param>
    /// <virtual-param name="symbols" kind="path" relative-to="invocation-directory">Local portable PDB</virtual-param>
    /// <examples><example>
    /// <from>dotnet.sourceLocations(string path, string assembly, string symbols)</from>
    /// <description>Resolve frame IL offsets with a matching local PE and Portable PDB. Only the document basename is exposed.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="StackId" type="int" nullable="false">Stack id.</column>
    /// <column name="Depth" type="int" nullable="false">Depth.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="IlOffset" type="int?" nullable="true">Il offset.</column>
    /// <column name="FileName" type="string?" nullable="true">File name.</column>
    /// <column name="LineNumber" type="int?" nullable="true">Line number.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="assembly" kind="path" relative-to="invocation-directory">Local PE assembly</virtual-param>
    /// <virtual-param name="symbols" kind="path" relative-to="invocation-directory">Local portable PDB</virtual-param>
    /// <examples><example>
    /// <from>dotnet.sourceHotspots(string path, string assembly, string symbols)</from>
    /// <description>Exclusive sample shares by local source line. Unresolved sites retain a status and count.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="FileName" type="string?" nullable="true">File name.</column>
    /// <column name="LineNumber" type="int?" nullable="true">Line number.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// <column name="ExclusiveSamples" type="long" nullable="false">Exclusive samples.</column>
    /// <column name="ExclusivePercent" type="double" nullable="false">Exclusive percent.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="assembly" kind="path" relative-to="invocation-directory">Local PE assembly</virtual-param>
    /// <virtual-param name="symbols" kind="path" relative-to="invocation-directory">Local portable PDB</virtual-param>
    /// <virtual-param name="processId">Scope by processId</virtual-param>
    /// <virtual-param name="startUs">Scope by startUs</virtual-param>
    /// <virtual-param name="endUs">Scope by endUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.sourceHotspots(string path, string assembly, string symbols, int processId, long startUs, long endUs)</from>
    /// <description>Exclusive sample shares by local source line. Unresolved sites retain a status and count.</description>
    /// <columns>
    /// <column name="TraceId" type="string" nullable="false">Trace id.</column>
    /// <column name="ProcessId" type="int" nullable="false">Process id.</column>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="FileName" type="string?" nullable="true">File name.</column>
    /// <column name="LineNumber" type="int?" nullable="true">Line number.</column>
    /// <column name="Status" type="string" nullable="false">Status.</column>
    /// <column name="ExclusiveSamples" type="long" nullable="false">Exclusive samples.</column>
    /// <column name="ExclusivePercent" type="double" nullable="false">Exclusive percent.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.comparisonQuality(string path, string candidate)</from>
    /// <description>Check capture-wide observation counts and selected durations before interpreting differences.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="BaselineStatus" type="string" nullable="false">Baseline status.</column>
    /// <column name="CandidateStatus" type="string" nullable="false">Candidate status.</column>
    /// <column name="BaselineDurationUs" type="long?" nullable="true">Baseline duration in microseconds.</column>
    /// <column name="CandidateDurationUs" type="long?" nullable="true">Candidate duration in microseconds.</column>
    /// <column name="BaselineObservations" type="long?" nullable="true">Baseline observations.</column>
    /// <column name="CandidateObservations" type="long?" nullable="true">Candidate observations.</column>
    /// <column name="Recommendation" type="string" nullable="false">Recommendation.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.comparisonQuality(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Check capture-wide observation counts and selected durations before interpreting differences.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="BaselineStatus" type="string" nullable="false">Baseline status.</column>
    /// <column name="CandidateStatus" type="string" nullable="false">Candidate status.</column>
    /// <column name="BaselineDurationUs" type="long?" nullable="true">Baseline duration in microseconds.</column>
    /// <column name="CandidateDurationUs" type="long?" nullable="true">Candidate duration in microseconds.</column>
    /// <column name="BaselineObservations" type="long?" nullable="true">Baseline observations.</column>
    /// <column name="CandidateObservations" type="long?" nullable="true">Candidate observations.</column>
    /// <column name="Recommendation" type="string" nullable="false">Recommendation.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareHotspots(string path, string candidate)</from>
    /// <description>Compare hotspots by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareHotspots(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Compare hotspots by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareAllocations(string path, string candidate)</from>
    /// <description>Compare allocations by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareAllocations(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Compare allocations by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareGc(string path, string candidate)</from>
    /// <description>Compare gcPauses by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareGc(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Compare gcPauses by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareContention(string path, string candidate)</from>
    /// <description>Compare contentions by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareContention(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Compare contentions by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareActivities(string path, string candidate)</from>
    /// <description>Compare activities by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareActivities(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Compare activities by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareJit(string path, string candidate)</from>
    /// <description>Compare jit by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// <virtual-constructor>
    /// <virtual-param name="path" kind="path" relative-to="invocation-directory">Trace or trace index</virtual-param>
    /// <virtual-param name="candidate" kind="path" relative-to="invocation-directory">Candidate trace or index</virtual-param>
    /// <virtual-param name="baselineProcessId">Scope by baselineProcessId</virtual-param>
    /// <virtual-param name="baselineStartUs">Scope by baselineStartUs</virtual-param>
    /// <virtual-param name="baselineEndUs">Scope by baselineEndUs</virtual-param>
    /// <virtual-param name="candidateProcessId">Scope by candidateProcessId</virtual-param>
    /// <virtual-param name="candidateStartUs">Scope by candidateStartUs</virtual-param>
    /// <virtual-param name="candidateEndUs">Scope by candidateEndUs</virtual-param>
    /// <examples><example>
    /// <from>dotnet.compareJit(string path, string candidate, int baselineProcessId, long baselineStartUs, long baselineEndUs, int candidateProcessId, long candidateStartUs, long candidateEndUs)</from>
    /// <description>Compare jit by qualified identity. Delta is candidate minus baseline. Use independent process windows for multi-process captures.</description>
    /// <columns>
    /// <column name="Measurement" type="string" nullable="false">Measurement.</column>
    /// <column name="ModuleName" type="string?" nullable="true">Module name.</column>
    /// <column name="MethodName" type="string?" nullable="true">Method name.</column>
    /// <column name="TypeName" type="string?" nullable="true">Type name.</column>
    /// <column name="ProviderName" type="string?" nullable="true">Provider name.</column>
    /// <column name="OperationName" type="string?" nullable="true">Operation name.</column>
    /// <column name="Unit" type="string" nullable="false">Unit.</column>
    /// <column name="Change" type="string" nullable="false">Change.</column>
    /// <column name="BaselineCount" type="long?" nullable="true">Baseline count.</column>
    /// <column name="CandidateCount" type="long?" nullable="true">Candidate count.</column>
    /// <column name="BaselineValue" type="double?" nullable="true">Baseline value.</column>
    /// <column name="CandidateValue" type="double?" nullable="true">Candidate value.</column>
    /// <column name="Delta" type="double?" nullable="true">Delta.</column>
    /// <column name="BaselinePerSecond" type="double?" nullable="true">Baseline per second.</column>
    /// <column name="CandidatePerSecond" type="double?" nullable="true">Candidate per second.</column>
    /// <column name="DeltaPerSecond" type="double?" nullable="true">Delta per second.</column>
    /// <column name="BaselineSamples" type="long?" nullable="true">Baseline samples.</column>
    /// <column name="CandidateSamples" type="long?" nullable="true">Candidate samples.</column>
    /// <column name="BaselinePercent" type="double?" nullable="true">Baseline percent.</column>
    /// <column name="CandidatePercent" type="double?" nullable="true">Candidate percent.</column>
    /// <column name="DeltaPercentagePoints" type="double?" nullable="true">Delta percentage points.</column>
    /// <column name="BaselineInclusivePercent" type="double?" nullable="true">Baseline inclusive percent.</column>
    /// <column name="CandidateInclusivePercent" type="double?" nullable="true">Candidate inclusive percent.</column>
    /// <column name="DeltaInclusivePercentagePoints" type="double?" nullable="true">Delta inclusive percentage points.</column>
    /// </columns>
    /// </example></examples>
    /// </virtual-constructor>
    /// </virtual-constructors>
    public DotNetSchema()
        : base("dotnet", Library()) { }

    private static MethodsAggregator Library()
    {
        var manager = new MethodsManager();
        manager.RegisterLibraries(new DotNetLibrary());
        return new MethodsAggregator(manager);
    }

    private static readonly FileSystemPathValidator Paths = new(
        AnalysisCatalog.All.ToDictionary(
            r => r.Name,
            r => AnalysisCatalog.Paths(r),
            StringComparer.OrdinalIgnoreCase
        ),
        provider: "DOTNET"
    );

    private static SchemaMethodInfo Method(Relation r) =>
        new(
            r.Name,
            new ConstructorInfo(
                null!,
                false,
                r.Name == "retentionPath" ? [("path", typeof(string)), ("address", typeof(long))]
                    : r.Name == "eventPayloads"
                        ?
                        [
                            ("path", typeof(string)),
                            ("provider", typeof(string)),
                            ("eventName", typeof(string)),
                            ("field", typeof(string)),
                        ]
                    : [("path", typeof(string))]
            )
        );

    private static IEnumerable<SchemaMethodInfo> Constructors(Relation relation)
    {
        if (AnalysisCatalog.Find(relation.Name) is not { } entry)
            return [Method(relation)];
        return entry.Signatures.Select(args =>
            new SchemaMethodInfo(relation.Name, new ConstructorInfo(null!, false, args)));
    }

    public override SchemaMethodInfo[] GetConstructors() =>
        AnalysisCatalog.All.SelectMany(Constructors).ToArray();

    public override SchemaMethodInfo[] GetRawConstructors(SourceMetadataContext context) =>
        GetConstructors();

    public override SchemaMethodInfo[] GetRawConstructors(
        string name,
        SourceMetadataContext context
    ) => Constructors(AnalysisCatalog.Resolve(name)).ToArray();

    public override ISchemaTable GetTableByName(
        string name,
        SourceMetadataContext context,
        params object?[] parameters
    )
    {
        Paths.Validate(name, parameters);
        return new DiagnosticTable(AnalysisCatalog.Resolve(name));
    }

    public override SourceDescriptor DescribeSource(
        string name,
        SourceDescribeContext context,
        params object?[] parameters
    )
    {
        var table = GetTableByName(name, context.MetadataContext, parameters);
        return new SourceDescriptor
        {
            Identity = context.Identity,
            Columns = table.Columns,
            RowType = table.Metadata.TableEntityType,
            PredicateCapabilities = ProviderRegex.PatternCapabilities(table.Columns, _ => true),
            Diagnostics = [],
            ContractDiagnostics = [],
        };
    }

    public override IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettings(
        string name,
        SourceRuntimeSettingsDescribeContext context,
        params object?[] parameters
    ) => [];

    internal bool EnablePlanning { get; init; } = true;

    public override SourcePlanResult TryPlanSource(
        string name,
        SourcePlanRequest request,
        params object?[] parameters
    )
    {
        Paths.Validate(name, parameters);
        return EnablePlanning && AnalysisCatalog.Find(name) == null
            ? DiagnosticPlan.Plan(Relation.Find(name), request)
            : SourcePlanResult.RejectAll(request);
    }

    public override RowSource<T> GetRowSource<T, TArguments>(
        string name,
        SourceExecutionContext context,
        TArguments parameters
    )
    {
        var relation = AnalysisCatalog.Resolve(name);
        if (relation.Row != typeof(T))
            throw new ArgumentException($"Expected {relation.Row.Name} for {relation.Name}.");
        if (AnalysisCatalog.Find(name) is { } entry)
        {
            Paths.Validate(name, parameters);
            var arguments = new AnalysisArguments(parameters.Count);
            parameters.Visit(ref arguments);
            arguments.Validate(entry);
            return new DiagnosticSource<T>(relation, arguments.Text(0), context, null, null, arguments);
        }
        var count = relation.Name switch
        {
            "eventPayloads" => 4,
            "retentionPath" => 2,
            _ => 1,
        };
        if (parameters.Count != count)
            throw new ArgumentException($"Expected {count} arguments for {relation.Name}.");
        Paths.Validate(name, parameters);
        for (int i = 0; i < (count == 4 ? 4 : 1); i++)
            if (string.IsNullOrWhiteSpace(parameters.GetValue<string>(i)))
                throw new ArgumentException($"Supply a nonempty argument at position {i}.");
        return new DiagnosticSource<T>(
            relation,
            parameters.GetValue<string>(0),
            context,
            name.Equals("eventPayloads", StringComparison.OrdinalIgnoreCase)
                ? new Selection(
                    parameters.GetValue<string>(1),
                    parameters.GetValue<string>(2),
                    parameters.GetValue<string>(3)
                )
                : null,
            name.Equals("retentionPath", StringComparison.OrdinalIgnoreCase)
                ? Address(parameters)
                : null
        );
    }

    private static long Address<TArguments>(TArguments args)
        where TArguments : ISourceArguments
    {
        if (args.Count != 2)
            throw new ArgumentException("Supply a path and integer object address.");
        var visitor = new AddressVisitor();
        args.Visit(ref visitor);
        return visitor.Value;
    }

    private struct AddressVisitor : IColumnValueVisitor
    {
        internal long Value;

        public void Visit<T>(int columnIndex, in T value)
        {
            if (columnIndex == 1)
                Value = value switch
                {
                    long l => l,
                    int i => i,
                    _ => throw new ArgumentException("Supply an integer object address."),
                };
        }
    }

    private sealed class DiagnosticTable(Relation relation) : ISchemaTable
    {
        public ISchemaColumn[] Columns { get; } =
            relation
                .Fields.Select((f, i) => (ISchemaColumn)new SchemaColumn(f.Name, i, f.PropertyType))
                .ToArray();
        public SchemaTableMetadata Metadata { get; } = new(relation.Row);

        public ISchemaColumn GetColumnByName(string name) =>
            GetColumnsByName(name).SingleOrDefault()!;

        public ISchemaColumn[] GetColumnsByName(string name) =>
            Columns.Where(c => c.ColumnName == name).ToArray();
    }

    private sealed class DiagnosticSource<T>(
        Relation relation,
        string path,
        SourceExecutionContext context,
        Selection? selection,
        long? address,
        AnalysisArguments? analysis = null
    ) : RowSourceBase<T>
    {
        protected override void CollectChunks(IChunkWriter<T> writer)
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(
                writer.CancellationToken,
                context.EndWorkToken
            );
            var progress = new DataSourceProgressReporter(context, relation.Name);
            progress.Begin();
            long count = 0;
            try
            {
                cancel.Token.ThrowIfCancellationRequested();
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                using var store = Open(cancel.Token);
                var metrics = context.Diagnostics;
                if (metrics.IsEnabled)
                {
                    metrics.AddMetric(
                        "DotNet.OpenUs",
                        System.Diagnostics.Stopwatch.GetElapsedTime(started).Ticks / 10
                    );
                    metrics.AddMetric(
                        "DotNet.IndexReads",
                        path.EndsWith(".midx", StringComparison.OrdinalIgnoreCase) ? 1 : 0
                    );
                    metrics.AddMetric("DotNet.DatabaseBytes", store.Bytes);
                    metrics.AddMetric("DotNet.DecodedRows", store.DecodedRows);
                    metrics.AddMetric("DotNet.StackFrames", store.Frames);
                    metrics.AddMetric("DotNet.HeapObjects", store.Objects);
                    metrics.AddMetric(
                        "DotNet.FilteredScans",
                        context.Plan.AcceptedPredicate == null ? 0 : 1
                    );
                    metrics.AddMetric(
                        "DotNet.OrderedScans",
                        context.Plan.AcceptedOrderBy.Count == 0 ? 0 : 1
                    );
                }
                if (context.WarningReporter != null && relation.Name != "diagnostics")
                {
                    if (selection != null && store.Coverage is { } coverage
                        && !coverage.Any(item => item.Matches(selection)))
                        context.ReportWarning(new DataSourceDiagnostic(
                            "DOTNET.PayloadNotMaterialized", "index", DataSourceDiagnosticSeverity.Warning,
                            "This field was not indexed. Rebuild from the capture with the matching --payload selector."));
                    if (store.Profile && relation.Name == "events")
                        context.ReportWarning(new DataSourceDiagnostic(
                            "DOTNET.MarkerEventsOnly", "index", DataSourceDiagnosticSeverity.Warning,
                            "This profile contains only event headers selected by --payload."));
                    var warned = new HashSet<string>();
                    foreach (var warning in store.Rows<DiagnosticRow>(Relation.Find("diagnostics")))
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        var scope = warning.Relation;
                        if (scope == "eventPayloads" && selection != null && store.Coverage is { } fields
                            && !fields.Any(item => item.Matches(selection) && item.MatchedRows == 0))
                            continue;
                        if (
                            scope != relation.Name
                            && !(scope == "events" && !relation.Heap)
                            && !(scope == "objects" && relation.Heap)
                            && !(scope == "dominators" && relation.Name == "retentionPath")
                        )
                            continue;
                        if (!warned.Add(scope))
                            continue;
                        // Treat message text in an externally supplied index as untrusted.
                        context.ReportWarning(
                            new DataSourceDiagnostic(
                                "DOTNET.IncompleteCapture",
                                "capture",
                                DataSourceDiagnosticSeverity.Warning,
                                $"Observations for {scope} may be incomplete. Query #dotnet.diagnostics for details."
                            )
                        );
                    }
                }
                var rows = analysis == null
                    ? store.Rows<T>(relation, DiagnosticPlan.Options(relation, context.Plan, selection), address)
                    : AnalysisCatalog.Find(relation.Name)!.Read(store, analysis).Cast<T>();
                foreach (var chunk in rows.Chunk(512))
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    foreach (var _ in chunk)
                        progress.RowRead();
                    writer.Write(chunk);
                    count += chunk.Length;
                }
            }
            catch (Microsoft.Data.Sqlite.SqliteException) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel.Token);
            }
            catch (AnalysisException error)
            {
                throw new DataSourceException(new DataSourceDiagnostic(
                    "DOTNET.Analysis", "input", error.Message,
                    new DataSourceDiagnosticOptions { FailureKind = DataSourceFailureKind.InvalidInput }), error);
            }
            catch (Exception error)
                when (error
                        is IOException
                            or InvalidDataException
                            or UnauthorizedAccessException
                            or Microsoft.Data.Sqlite.SqliteException
                            or Microsoft.Diagnostics.Runtime.ClrDiagnosticsException
                            or BadImageFormatException
                            or DllNotFoundException
                            or FormatException
                            or ArgumentException
                )
            {
                var (kind, fix) = error switch
                {
                    FileNotFoundException => (
                        DataSourceFailureKind.ResourceNotFound,
                        "Choose an existing file on the server."
                    ),
                    UnauthorizedAccessException => (
                        DataSourceFailureKind.AccessDenied,
                        "Check read access and the temporary directory."
                    ),
                    _ when path.EndsWith(".midx", StringComparison.OrdinalIgnoreCase) => (
                        DataSourceFailureKind.InvalidInput,
                        "Rebuild the index from the original capture with musoq dotnet index."
                    ),
                    _ when path.EndsWith(".nettrace", StringComparison.OrdinalIgnoreCase) => (
                        DataSourceFailureKind.InvalidInput,
                        "Use a complete EventPipe trace and check temporary disk space."
                    ),
                    _ => (
                        DataSourceFailureKind.InvalidInput,
                        "Use a complete heap dump and a local runtime with the matching DAC and architecture."
                    ),
                };
                throw new DataSourceException(
                    new DataSourceDiagnostic(
                        "DOTNET.CaptureRead",
                        "input",
                        "The diagnostic artifact could not be read.",
                        new DataSourceDiagnosticOptions
                        {
                            FailureKind = kind,
                            ArgumentName = "path",
                            ArgumentIndex = 0,
                            SuggestedFixes = [fix],
                        }
                    ),
                    error
                );
            }
            finally
            {
                context.Diagnostics.AddMetric("DotNet.RowsEmitted", count);
                progress.End(count);
            }
        }

        private Store Open(CancellationToken token)
        {
            if (analysis != null && !AnalysisArguments.IsTrace(path))
                throw new ArgumentException("Analysis requires an EventPipe trace or trace index.");
            var fields = relation.Name == "markerWindows" ? analysis!.Markers() : null;
            var store = Store.Read(path, token, selection, analysis == null ? relation : null, fields);
            if (analysis == null && !store.Retains(relation.Name))
            {
                store.Dispose();
                throw new DataSourceException(new DataSourceDiagnostic(
                    "DOTNET.NotIndexed", "index", "The requested relation was not indexed.",
                    new DataSourceDiagnosticOptions
                    {
                        FailureKind = DataSourceFailureKind.InvalidInput,
                        SuggestedFixes = ["Rebuild a full index from the original capture."],
                    }));
            }
            if (relation.Name == "diagnostics" || relation.Heap == store.IsHeap)
                return store;
            store.Dispose();
            throw new DataSourceException(
                new DataSourceDiagnostic(
                    "DOTNET.ArtifactKind",
                    "input",
                    "The artifact does not contain this kind of diagnostic data.",
                    new DataSourceDiagnosticOptions
                    {
                        FailureKind = DataSourceFailureKind.InvalidInput,
                        ArgumentName = "path",
                        ArgumentIndex = 0,
                        SuggestedFixes =
                        [
                            relation.Heap
                                ? "Use a managed heap dump or its index."
                                : "Use a .nettrace file or its index.",
                        ],
                    }
                )
            );
        }
    }
}

public sealed class DotNetLibrary : LibraryBase;

public sealed class DotNetSchemaProvider : ICompilationDependencyProvider
{
    /// <summary>Only the stock provider has this build's fixed binding and planning contract.</summary>
    public CompilationDependencyIdentity? CompilationIdentity =>
        GetType() == typeof(DotNetSchemaProvider) ? Contract : null;

    private static readonly CompilationDependencyIdentity Contract =
        new(typeof(DotNetSchemaProvider).Module.ModuleVersionId.ToString("N"), 1);

    public ISchema GetSchema(string schema) => new DotNetSchema();
}
