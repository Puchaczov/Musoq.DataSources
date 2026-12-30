#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Musoq.DataSources.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Exceptions;
using Musoq.Schema.Managers;
using Musoq.Schema.Optimization;
using Musoq.Schema.Reflection;

using Musoq.DataSources.Search.Entities;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Planning;
using Musoq.DataSources.Search.Components.Traversal;
using Musoq.DataSources.Search.Sources;
using Musoq.DataSources.Search.Tables;

namespace Musoq.DataSources.Search;

/// <description>
///     Recognized datasource failures provide structured errors with suggested fixes; supported fallbacks report non-throwing warnings.
///     Filesystem path arguments reject control characters and characters invalid on the current operating system.
///     Provides deterministic literal, regular-expression and raw-byte search over files below a requested root.
/// </description>
/// <short-description>
///     Provides deterministic literal, regular-expression and raw-byte search over files below a requested root.
/// </short-description>
/// <project-url>https://github.com/Puchaczov/Musoq.DataSources</project-url>
/// <summary>Provides deterministic Search sources for literal or regular-expression matches, raw-byte occurrences and eligible paths.</summary>
/// <remarks>
///     Typed structural constructors are the preferred SQL surface. Simple
///     two-argument calls retain their meaning: text is literal and
///     case-sensitive, directory scope is recursive, repository ignores
///     are respected, hidden entries are excluded, and links are not
///     followed. Use <c>CaseMode: 'insensitive'</c> explicitly. The SQL
///     word <c>Case</c> is reserved by the current Core grammar. An insensitive
///     literal match projects the spelling found in the file.
///
///     Use paths for an eligible-file manifest, files for one row per
///     matching file, lines for one row per matching physical line,
///     matches for one row per occurrence, many for labeled literal and
///     regex occurrences, counts for exact per-file totals including
///     zero-hit eligible text files, audit for one terminal count-scan
///     outcome, and bytes for raw data without text decoding.
///
///     Include and Exclude are root-relative path globs, not SQL LIKE
///     patterns. TAKE limits accepted output and does not promise a
///     deterministic path prefix when parallel workers are enabled; use
///     ORDER BY when result order matters. Omitted literal record limits, including for literal-only many requests,
///     preserve streaming long-line behavior. Regex records, and an
///     explicitly supplied MaxRecordBytes, are bounded at 1 MiB. Regex mode
///     defaults to physical-line records when Records is omitted.
///     Bounded-multiline framing requires explicit Records options.
/// </remarks>
public sealed class SearchSchema : SchemaBase
{
    internal static readonly ProviderDiagnostics Reports = new("SEARCH", fileSystem: true, classify: SearchDiagnosticReport.Error);

    private static readonly FileSystemPathValidator PathValidator = new(
        new Dictionary<string, FileSystemPathValidator.Argument[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["matches"] = [new(0, "root")],
            ["lines"] = [new(0, "root")],
            ["files"] = [new(0, "root")],
            ["counts"] = [new(0, "root")],
            ["paths"] = [new(0, "root")],
            ["many"] = [new(0, "root")],
            ["bytes"] = [new(0, "root")],
            ["audit"] = [new(0, "root")]
        },
        static (message, exception) => new SearchRequestException(SearchDiagnosticCatalog.InvalidPath(exception, message), exception), provider: "SEARCH");

    private const string SchemaName = "search";
    private const string MatchesTable = "matches";
    private const string LinesTable = "lines";
    private const string FilesTable = "files";
    private const string CountsTable = "counts";
    private const string PathsTable = "paths";
    private const string ManyTable = "many";
    private const string BytesTable = "bytes";
    private const string AuditTable = "audit";

    // Compiled queries can invoke registered typed constructors directly.
    internal static void ValidateRoot(string root)
    {
        PathValidator.Validate(PathsTable, SourceArguments.Create(root, SourceArguments.Empty));
    }

    /// <virtual-constructors>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="pattern">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.matches(string root, string pattern[, SearchMatchOptionsInput options])</from>
    ///                 <description>Returns one typed row for every non-overlapping occurrence. Omitted options mean literal, sensitive, loss-tolerant automatic encoding and recursive scope. Automatic decoding recognizes UTF-8 and UTF-16 BOMs; explicit legacy encodings are available when the source encoding is known.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="PatternId" type="string?" nullable="true">Null for the single-pattern scaffold</column>
    ///                     <column name="MatchIndex" type="long" nullable="false">Zero-based occurrence ordinal within the path</column>
    ///                     <column name="ByteOffset" type="long?" nullable="true">Original-byte start when the decoded span is losslessly mapped</column>
    ///                     <column name="ByteLength" type="long?" nullable="true">Original-byte length when the decoded span is losslessly mapped</column>
    ///                     <column name="LineNumber" type="long" nullable="false">One-based physical line containing the occurrence</column>
    ///                     <column name="Utf16Column" type="long" nullable="false">Zero-based UTF-16 column within the line</column>
    ///                     <column name="Utf16Length" type="long" nullable="false">Match length in UTF-16 code units</column>
    ///                     <column name="MatchText" type="string?" nullable="true">Actual matched source spelling when retained by the projection</column>
    ///                     <column name="Captures" type="IReadOnlyList&lt;SearchCapture&gt;" nullable="false">Typed regular-expression captures; empty for literal matches</column>
    ///                     <column name="Context" type="IReadOnlyList&lt;SearchContextLine&gt;" nullable="false">Bounded adjacent physical lines; empty when context is disabled or not projected</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="patterns">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.many(string root, IReadOnlyList&lt;SearchPatternInput&gt; patterns[, SearchManyOptionsInput options])</from>
    ///                 <description>Returns one typed row for every non-overlapping occurrence of each labeled literal or regex pattern. The SQL collection form is array { (Id: 'todo', Pattern: 'TODO'), (Id: 'issue', Pattern: 'ISSUE-[0-9]+', Mode: 'regex') }.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="PatternId" type="string?" nullable="true">The request label for the matched pattern</column>
    ///                     <column name="MatchIndex" type="long" nullable="false">Zero-based occurrence ordinal within the path and pattern label</column>
    ///                     <column name="ByteOffset" type="long?" nullable="true">Original-byte start when the decoded span is losslessly mapped</column>
    ///                     <column name="ByteLength" type="long?" nullable="true">Original-byte length when the decoded span is losslessly mapped</column>
    ///                     <column name="LineNumber" type="long" nullable="false">One-based physical line containing the occurrence</column>
    ///                     <column name="Utf16Column" type="long" nullable="false">Zero-based UTF-16 column within the line</column>
    ///                     <column name="Utf16Length" type="long" nullable="false">Match length in UTF-16 code units</column>
    ///                     <column name="MatchText" type="string?" nullable="true">Matched source spelling for literals or matched value for regex</column>
    ///                     <column name="Captures" type="IReadOnlyList&lt;SearchCapture&gt;" nullable="false">Captures for regex rows; empty for literal rows</column>
    ///                     <column name="Context" type="IReadOnlyList&lt;SearchContextLine&gt;" nullable="false">Bounded adjacent physical lines when requested and projected; otherwise empty</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="patternHex">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.bytes(string root, string patternHex[, SearchBytesOptionsInput options])</from>
    ///                 <description>Returns one typed row for every leftmost, non-overlapping raw-byte occurrence. Hex text uses two nibbles per byte; wildcard nibbles and an optional typed mask are supported.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="Origin" type="string?" nullable="true">Null for a local path row</column>
    ///                     <column name="PatternId" type="string?" nullable="true">Null for the single-pattern source</column>
    ///                     <column name="MatchIndex" type="long" nullable="false">Zero-based occurrence ordinal within the path</column>
    ///                     <column name="ByteOffset" type="long" nullable="false">Original input byte start</column>
    ///                     <column name="ByteLength" type="long" nullable="false">Original input byte length</column>
    ///                     <column name="MatchedBytes" type="byte[]?" nullable="true">Matched source bytes when requested by the projection</column>
    ///                     <column name="WindowStartByteOffset" type="long?" nullable="true">Actual bounded window start after beginning-of-file clipping</column>
    ///                     <column name="WindowByteLength" type="long?" nullable="true">Actual bounded window length after boundary clipping</column>
    ///                     <column name="WindowComplete" type="bool?" nullable="true">False when the requested before/after bounds were clipped at a file boundary</column>
    ///                     <column name="WindowBytes" type="byte[]?" nullable="true">Bounded same-read window bytes when requested by the projection</column>
    ///                     <column name="LineNumber" type="long?" nullable="true">Null for raw byte matches</column>
    ///                     <column name="Utf16Column" type="long?" nullable="true">Null for raw byte matches</column>
    ///                     <column name="Utf16Length" type="long?" nullable="true">Null for raw byte matches</column>
    ///                     <column name="MatchText" type="string?" nullable="true">Null for raw byte matches</column>
    ///                     <column name="LineText" type="string?" nullable="true">Null for raw byte matches</column>
    ///                     <column name="Captures" type="IReadOnlyList&lt;SearchCapture&gt;" nullable="false">Empty for raw byte matches</column>
    ///                     <column name="Context" type="IReadOnlyList&lt;SearchContextLine&gt;" nullable="false">Empty for raw byte matches</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="pattern">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.lines(string root, string pattern[, SearchScanOptionsInput options])</from>
    ///                 <description>Returns one typed row for every physical line containing one or more non-overlapping occurrences. Omitted options mean literal, sensitive, loss-tolerant automatic encoding and recursive scope.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="Origin" type="string?" nullable="true">Null for a local path row</column>
    ///                     <column name="PatternId" type="string?" nullable="true">Null for the single-pattern scaffold</column>
    ///                     <column name="LineNumber" type="long" nullable="false">One-based physical line number</column>
    ///                     <column name="ByteOffset" type="long?" nullable="true">Original-byte start when the decoded line is losslessly mapped</column>
    ///                     <column name="LineText" type="string?" nullable="true">Decoded physical line including its terminator when available</column>
    ///                     <column name="OccurrenceCount" type="long" nullable="false">Number of occurrences on the physical line</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="pattern">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.files(string root, string pattern[, SearchScanOptionsInput options])</from>
    ///                 <description>Returns one typed row for every eligible file containing at least one occurrence. Omitted options mean literal, sensitive, loss-tolerant automatic encoding and recursive scope.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="Origin" type="string?" nullable="true">Null for a local path row</column>
    ///                     <column name="PatternId" type="string?" nullable="true">Null for the single-pattern scaffold</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="pattern">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.counts(string root, string pattern[, SearchScanOptionsInput options])</from>
    ///                 <description>Returns one exact count row for every eligible file completed by the scan, including zero-hit files. Omitted options mean literal, sensitive, loss-tolerant automatic encoding and recursive scope.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="Origin" type="string?" nullable="true">Null for a local path row</column>
    ///                     <column name="PatternId" type="string?" nullable="true">Null for the single-pattern scaffold</column>
    ///                     <column name="OccurrenceCount" type="long" nullable="false">Number of occurrences in the file</column>
    ///                     <column name="MatchingLineCount" type="long" nullable="false">Number of physical lines containing an occurrence</column>
    ///                     <column name="BytesScanned" type="long" nullable="false">Original input bytes scanned for the file</column>
    ///                     <column name="Complete" type="bool" nullable="false">True for every emitted exact count row</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.paths(string root[, SearchPathsOptionsInput options])</from>
    ///                 <description>Returns one typed row for every eligible regular-file path without opening file content. Omitted options mean recursive scope, hidden exclusion and no path-count limit.</description>
    ///                 <columns>
    ///                     <column name="Path" type="string" nullable="false">Path relative to the requested root</column>
    ///                     <column name="Origin" type="string?" nullable="true">Null for a local path row</column>
    ///                     <column name="EntryKind" type="string" nullable="false">The stable local entry kind, file</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="root" kind="path" relative-to="invocation-directory">Root file or directory; it is required and is never inferred from the working directory</virtual-param>
    ///         <virtual-param name="pattern">Literal text, typed pattern collection, or hexadecimal byte pattern</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>search.audit(string root, string pattern[, SearchScanOptionsInput options])</from>
    ///                 <description>Executes a fresh count scan and returns one typed terminal summary row for that execution. Omitted options mean literal, sensitive, loss-tolerant automatic encoding and recursive scope.</description>
    ///                 <columns>
    ///                     <column name="Root" type="string" nullable="false">Requested root representation</column>
    ///                     <column name="ScanId" type="string" nullable="false">Opaque identifier for this execution</column>
    ///                     <column name="ScopeFingerprint" type="string" nullable="false">Stable fingerprint of the requested scope</column>
    ///                     <column name="Outcome" type="int" nullable="false">Terminal execution outcome represented by the SearchOutcome value</column>
    ///                     <column name="TerminalReason" type="string" nullable="false">Stable terminal reason</column>
    ///                     <column name="Complete" type="bool" nullable="false">Whether the result is complete under the outcome contract</column>
    ///                     <column name="ScopeExhausted" type="bool" nullable="false">Whether the eligible scope was exhausted</column>
    ///                     <column name="QuerySatisfied" type="bool" nullable="false">Whether an explicit positive query demand was satisfied</column>
    ///                     <column name="CountsExact" type="bool" nullable="false">Whether counters are exact for the resolved scope</column>
    ///                     <column name="ScopeResolved" type="bool" nullable="false">Whether the requested root was resolved</column>
    ///                     <column name="VisitedFiles" type="long" nullable="false">Visited file candidates</column>
    ///                     <column name="EligibleFiles" type="long" nullable="false">Eligible file candidates</column>
    ///                     <column name="FilesOpened" type="long" nullable="false">Content files opened</column>
    ///                     <column name="FilesRead" type="long" nullable="false">Files whose readers opened successfully</column>
    ///                     <column name="FilesCompleted" type="long" nullable="false">Files completed by the scan</column>
    ///                     <column name="FilesFailed" type="long" nullable="false">Files that failed during processing</column>
    ///                     <column name="BinaryFilesSkipped" type="long" nullable="false">Files skipped by binary policy</column>
    ///                     <column name="BytesScanned" type="long" nullable="false">Bytes attributed to completed text-file scans</column>
    ///                     <column name="FilesMatched" type="long" nullable="false">Completed files with observed matches</column>
    ///                     <column name="MatchingLines" type="long" nullable="false">Distinct matching physical lines</column>
    ///                     <column name="Occurrences" type="long" nullable="false">Matcher occurrences observed</column>
    ///                     <column name="ObservedRows" type="long" nullable="false">Rows observed by the underlying count scan</column>
    ///                     <column name="FailureCode" type="string?" nullable="true">Bounded failure code when execution failed or was partial</column>
    ///                     <column name="FailurePath" type="string?" nullable="true">Bounded failure path when available</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    /// </virtual-constructors>
    /// <summary>Initializes the Search schema and registers its library methods.</summary>
    public SearchSchema()
        : base(SchemaName, CreateLibrary())
    {
        AddTable<SearchMatchesTable>(MatchesTable);
        AddTable<SearchLinesTable>(LinesTable);
        AddTable<SearchFilesTable>(FilesTable);
        AddTable<SearchCountsTable>(CountsTable);
        AddTable<SearchPathsTable>(PathsTable);
        AddTable<SearchBytesTable>(BytesTable);
        AddTable<SearchAuditsTable>(AuditTable);

        AddTypedSource<SearchMatchesTypedSource>(MatchesTable);
        AddTypedSource<SearchLinesTypedSource>(LinesTable);
        AddTypedSource<SearchFilesTypedSource>(FilesTable);
        AddTypedSource<SearchCountsTypedSource>(CountsTable);
        AddTypedSource<SearchPathsTypedSource>(PathsTable);
        AddTypedSource<SearchManyTypedSource>(ManyTable);
        AddTypedSource<SearchBytesTypedSource>(BytesTable);
        AddTypedSource<SearchAuditTypedSource>(AuditTable);
    }

    /// <summary>
    ///     Gets the table metadata for the requested Search source.
    /// </summary>
    /// <param name="name">Data source name.</param>
    /// <param name="metadataContext">Metadata context.</param>
    /// <param name="parameters">Parameters to pass to the data source.</param>
    /// <returns>Requested table metadata.</returns>
    public override ISchemaTable GetTableByName(
        string name,
        SourceMetadataContext metadataContext,
        params object?[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return GetTableByNameCore(name, metadataContext, parameters); }
        catch (Exception error) when (Reports.TryMap(error, metadataContext?.EndWorkToken ?? default, out var failure)) { throw failure; }
    }

    private ISchemaTable GetTableByNameCore(
        string name,
        SourceMetadataContext metadataContext,
        params object?[] parameters)
    {
        return name.ToLowerInvariant() switch
        {
            MatchesTable or ManyTable => new SearchMatchesTable(),
            LinesTable => new SearchLinesTable(),
            FilesTable => new SearchFilesTable(),
            CountsTable => new SearchCountsTable(),
            PathsTable => new SearchPathsTable(),
            BytesTable => new SearchBytesTable(),
            AuditTable => new SearchAuditsTable(),
            _ => throw new TableNotFoundException(nameof(name))
        };
    }

    /// <summary>
    ///     Gets the Search row source for the requested constructor.
    /// </summary>
    /// <typeparam name="T">Requested row type.</typeparam>
    /// <param name="name">Data source name.</param>
    /// <param name="executionContext">Execution context.</param>
    /// <param name="parameters">Source-specific parameters.</param>
    /// <returns>Typed Search row source.</returns>
    public override RowSource<T> GetRowSource<T, TArguments>(
        string name,
        SourceExecutionContext executionContext,
        TArguments parameters)
    {
        PathValidator.Validate(name, parameters);
        return Reports.Run(() => GetRowSourceCore<T, TArguments>(name, executionContext, parameters), executionContext?.EndWorkToken ?? default);
    }

    private RowSource<T> GetRowSourceCore<T, TArguments>(
        string name,
        SourceExecutionContext executionContext,
        TArguments parameters)
        where TArguments : struct, ISourceArguments
    {
        if (!IsKnownSource(name))
        {
            throw new SourceNotFoundException(
                $"Search source '{name}' was not found. Use one of: matches, lines, files, counts, audit, paths, many, bytes.");
        }

        try
        {
            return base.GetRowSource<T, TArguments>(name, executionContext, parameters);
        }
        catch (MethodResolutionException exception)
        {
            throw new SearchRequestException(
                SearchDiagnosticCatalog.InvalidArgument("arguments"),
                exception);
        }
    }

    /// <summary>
    ///     Describes the resolved Search source without reading its content.
    /// </summary>
    /// <param name="name">Data source name.</param>
    /// <param name="context">Source description context.</param>
    /// <param name="parameters">Source-specific parameters.</param>
    /// <returns>Static source descriptor.</returns>
    public override SourceDescriptor DescribeSource(
        string name,
        SourceDescribeContext context,
        params object?[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return DescribeSourceCore(name, context, parameters); }
        catch (Exception error) when (Reports.TryMap(error, context?.MetadataContext?.EndWorkToken ?? default, out var failure)) { throw failure; }
    }

    private SourceDescriptor DescribeSourceCore(
        string name,
        SourceDescribeContext context,
        params object?[] parameters)
    {
        var table = GetTableByName(name, context.MetadataContext, parameters);

        return new SourceDescriptor
        {
            Identity = context.Identity,
            ExecutionPermissions = name.ToLowerInvariant() is "lines" or "matches" or "files"
                ? SourceExecutionPermissions.ExactCount
                : SourceExecutionPermissions.None,
            Columns = table.Columns,
            PredicateCapabilities = SearchPatternColumns.Get(name)?.Capabilities(table.Columns) ?? SourcePredicateCapabilities.None,
            RowType = table.Metadata.TableEntityType,
            Diagnostics = [],
            ContractDiagnostics = []
        };
    }

    /// <summary>
    ///     Describes Search runtime settings.
    /// </summary>
    /// <param name="name">Data source name.</param>
    /// <param name="context">Runtime settings description context.</param>
    /// <param name="parameters">Root and literal parameters.</param>
    /// <returns>Execution-phase worker and buffered-output settings.</returns>
    public override IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettings(
        string name,
        SourceRuntimeSettingsDescribeContext context,
        params object?[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return DescribeSourceRuntimeSettingsCore(name, context, parameters); }
        catch (Exception error) when (Reports.TryMap(error, default, out var failure)) { throw failure; }
    }

    private IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettingsCore(
        string name,
        SourceRuntimeSettingsDescribeContext context,
        params object?[] parameters)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.MetadataContext.EndWorkToken.ThrowIfCancellationRequested();

        var textReadSettings = name.ToLowerInvariant() is "lines" or "matches" or "counts" or "files" or "many"
            ? new[] { new SourceRuntimeSettingRequirement(
                SearchSharedTextPrefix.SettingName,
                Required: false,
                Secret: false,
                SourceRuntimeSettingPhase.Execution,
                "Use stable (default) or shared-prefix to scan complete lines from files open for append.") }
            : Array.Empty<SourceRuntimeSettingRequirement>();
        return
        [
            new SourceRuntimeSettingRequirement(
                "search.max_parallelism",
                Required: false,
                Secret: false,
                SourceRuntimeSettingPhase.Execution,
                "Optional worker count for Search file scans. Zero or omission uses twice the CPU count, clamped to 1 through 8; explicit values are 1 through 32."),
            new SourceRuntimeSettingRequirement(
                "search.buffered_output_bytes",
                Required: false,
                Secret: false,
                SourceRuntimeSettingPhase.Execution,
                "Optional per-query buffered output budget in bytes. The default is 33554432; valid values are 65536 through 536870912."),
            ..textReadSettings
        ];
    }

    /// <summary>
    ///     Plans the Search source's conservative scalar predicate pushdown.
    /// </summary>
    /// <param name="name">Data source name.</param>
    /// <param name="request">Source planning request.</param>
    /// <param name="parameters">Root and literal parameters.</param>
    /// <returns>Source plan with accepted scalar predicates and residual work.</returns>
    public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return TryPlanSourceCore(name, request, parameters); }
        catch (Exception error) when (Reports.TryMap(error, request?.CancellationToken ?? default, out var failure)) { throw failure; }
    }

    private SourcePlanResult TryPlanSourceCore(string name, SourcePlanRequest request, params object?[] parameters)
    {
        return SearchSourcePlanner.Plan(name, request);
    }

    /// <summary>
    ///     Gets constructor metadata for all Search data sources.
    /// </summary>
    /// <returns>Search data source constructors.</returns>
    public override SchemaMethodInfo[] GetConstructors()
    {
        return base.GetConstructors();
    }

    /// <summary>
    ///     Gets raw constructor metadata for a Search data source method.
    /// </summary>
    /// <param name="methodName">Data source method name.</param>
    /// <param name="metadataContext">Metadata context.</param>
    /// <returns>Matching constructor metadata.</returns>
    public override SchemaMethodInfo[] GetRawConstructors(
        string methodName,
        SourceMetadataContext metadataContext)
    {
        ArgumentNullException.ThrowIfNull(metadataContext);
        metadataContext.EndWorkToken.ThrowIfCancellationRequested();
        return TypedConstructors()
            .Where(constructor => constructor.MethodName.Equals(methodName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    /// <summary>
    ///     Gets raw constructor metadata for all Search data source methods.
    /// </summary>
    /// <param name="metadataContext">Metadata context.</param>
    /// <returns>Search data source constructors.</returns>
    public override SchemaMethodInfo[] GetRawConstructors(SourceMetadataContext metadataContext)
    {
        ArgumentNullException.ThrowIfNull(metadataContext);
        metadataContext.EndWorkToken.ThrowIfCancellationRequested();
        return TypedConstructors();
    }

    private static SchemaMethodInfo[] TypedConstructors()
    {
        return
        [
            CreateMethod(MatchesTable, ("root", typeof(string)), ("pattern", typeof(string))),
            CreateMethod(MatchesTable, ("root", typeof(string)), ("pattern", typeof(string)), ("options", typeof(SearchMatchOptionsInput))),
            CreateMethod(ManyTable, ("root", typeof(string)), ("patterns", typeof(IReadOnlyList<SearchPatternInput>))),
            CreateMethod(ManyTable, ("root", typeof(string)), ("patterns", typeof(IReadOnlyList<SearchPatternInput>)), ("options", typeof(SearchManyOptionsInput))),
            CreateMethod(LinesTable, ("root", typeof(string)), ("pattern", typeof(string))),
            CreateMethod(LinesTable, ("root", typeof(string)), ("pattern", typeof(string)), ("options", typeof(SearchScanOptionsInput))),
            CreateMethod(FilesTable, ("root", typeof(string)), ("pattern", typeof(string))),
            CreateMethod(FilesTable, ("root", typeof(string)), ("pattern", typeof(string)), ("options", typeof(SearchScanOptionsInput))),
            CreateMethod(CountsTable, ("root", typeof(string)), ("pattern", typeof(string))),
            CreateMethod(CountsTable, ("root", typeof(string)), ("pattern", typeof(string)), ("options", typeof(SearchScanOptionsInput))),
            CreateMethod(PathsTable, ("root", typeof(string))),
            CreateMethod(PathsTable, ("root", typeof(string)), ("options", typeof(SearchPathsOptionsInput))),
            CreateMethod(BytesTable, ("root", typeof(string)), ("patternHex", typeof(string))),
            CreateMethod(BytesTable, ("root", typeof(string)), ("patternHex", typeof(string)), ("options", typeof(SearchBytesOptionsInput))),
            CreateMethod(AuditTable, ("root", typeof(string)), ("pattern", typeof(string))),
            CreateMethod(AuditTable, ("root", typeof(string)), ("pattern", typeof(string)), ("options", typeof(SearchScanOptionsInput)))
        ];
    }

    private static SchemaMethodInfo CreateMethod(
        string methodName,
        params (string Name, Type Type)[] arguments)
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            arguments);

        return new SchemaMethodInfo(methodName, constructorInfo);
    }

    private static MethodsAggregator CreateLibrary()
    {
        var methodsManager = new MethodsManager();
        var library = new SearchLibrary();

        methodsManager.RegisterLibraries(library);

        return new MethodsAggregator(methodsManager);
    }

    private static bool IsKnownSource(string? name)
    {
        return name is not null &&
               (name.Equals(MatchesTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(ManyTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(LinesTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(FilesTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(CountsTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(PathsTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(BytesTable, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(AuditTable, StringComparison.OrdinalIgnoreCase));
    }
}
