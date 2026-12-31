using Musoq.DataSources.Structured;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Musoq.DataSources.Common;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.SeparatedValues.Sources;
using Musoq.DataSources.SeparatedValues.Tables;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Managers;
using Musoq.Schema.Optimization;
using Musoq.Schema.Reflection;

namespace Musoq.DataSources.SeparatedValues;

/// <description>
///     Recognized datasource failures provide structured errors with suggested fixes; supported fallbacks report non-throwing warnings.
///     Filesystem path arguments reject control characters and characters invalid on the current operating system.
///     Streams strict UTF-8 comma-, tab-, and semicolon-separated files with bounded schema resolution.
/// </description>
/// <short-description>
///     Streams strict UTF-8 separated-values files with dynamic columns.
/// </short-description>
/// <project-url>https://github.com/Puchaczov/Musoq.DataSources</project-url>
public class SeparatedValuesSchema : SchemaBase, IQueryScopedRowSourceSchema
{
    internal static readonly ProviderDiagnostics Reports = new("SEPARATEDVALUES", fileSystem: true, classify: static error => StructuredDiagnostics.Map("SEPARATEDVALUES", error));

    private static readonly FileSystemPathValidator PathValidator = new(
        new Dictionary<string, FileSystemPathValidator.Argument[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["comma"] = [new(0, "path")],
            ["tab"] = [new(0, "path")],
            ["semicolon"] = [new(0, "path")],
            ["delimited"] = [new(0, "path")]
        }, provider: "SEPARATEDVALUES");

    private const string SchemaName = "SeparatedValues";
    private const string CommaTable = "comma";
    private const string TabTable = "tab";
    private const string SemicolonTable = "semicolon";
    private const string DelimitedTable = "delimited";
    private readonly SeparatedValuesPipelineModules _modules;
    private readonly AsyncLocal<PendingContract?> _pendingContract = new();

    /// <virtual-constructors>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to a strict UTF-8 separated-values file; UTF-8 BOM is allowed</virtual-param>
    ///         <virtual-param name="hasHeader">Whether the first logical record is a header</virtual-param>
    ///         <virtual-param name="skipLines">Number of physical preamble lines to skip</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>separatedvalues.comma(string path, bool hasHeader, int skipLines)</from>
    ///                 <description>Resolves a bounded CSV schema and streams requested columns</description>
    ///                 <columns isDynamic="true"></columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to a strict UTF-8 separated-values file; UTF-8 BOM is allowed</virtual-param>
    ///         <virtual-param name="hasHeader">Whether the first logical record is a header</virtual-param>
    ///         <virtual-param name="skipLines">Number of physical preamble lines to skip</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>separatedvalues.tab(string path, bool hasHeader, int skipLines)</from>
    ///                 <description>Resolves a bounded TSV schema and streams requested columns</description>
    ///                 <columns isDynamic="true"></columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to a strict UTF-8 separated-values file; UTF-8 BOM is allowed</virtual-param>
    ///         <virtual-param name="hasHeader">Whether the first logical record is a header</virtual-param>
    ///         <virtual-param name="skipLines">Number of physical preamble lines to skip</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>separatedvalues.semicolon(string path, bool hasHeader, int skipLines)</from>
    ///                 <description>Resolves a bounded semicolon-separated schema and streams requested columns</description>
    ///                 <columns isDynamic="true"></columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to a strict UTF-8 separated-values file; UTF-8 BOM is allowed</virtual-param>
    ///         <virtual-param name="delimiter">Explicit single ASCII delimiter</virtual-param>
    ///         <virtual-param name="hasHeader">Whether the first logical record is a header</virtual-param>
    ///         <virtual-param name="skipLines">Number of physical preamble lines to skip</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>separatedvalues.delimited(string path, string delimiter, bool hasHeader, int skipLines)</from>
    ///                 <description>Reads a separated-values file using the explicitly supplied ASCII delimiter</description>
    ///                 <columns isDynamic="true"></columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    /// </virtual-constructors>
    public SeparatedValuesSchema()
        : this(SeparatedValuesPipelineModules.Default)
    {
    }

    internal SeparatedValuesSchema(SeparatedValuesPipelineModules modules)
        : base(SchemaName.ToLowerInvariant(), CreateLibrary())
    {
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
    }

    /// <summary>
    ///     Gets the table name based on the given data source and parameters.
    /// </summary>
    /// <param name="name">Data Source name</param>
    /// <param name="metadataContext">Metadata context</param>
    /// <param name="parameters">Parameters to pass to data source</param>
    /// <returns>Requested table metadata</returns>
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
        var sourceParameters = ParseParameters(name, parameters);

        return name.ToLowerInvariant() switch
        {
            CommaTable or TabTable or SemicolonTable or DelimitedTable => CreateTable(
                sourceParameters.Separator,
                metadataContext,
                sourceParameters),
            _ => base.GetTableByName(name, metadataContext, parameters)
        };
    }

    /// <summary>
    ///     Gets the data source based on the given data source and parameters.
    /// </summary>
    /// <param name="name">Data source name</param>
    /// <param name="executionContext">Execution context</param>
    /// <param name="parameters">Parameters to pass data to data source</param>
    /// <returns>Data source</returns>
    public override RowSource<T> GetRowSource<T, TArguments>(
        string name,
        SourceExecutionContext executionContext,
        TArguments parameters)
    {
        PathValidator.Validate(name, parameters);
        return Reports.Run(() => Reports.Wrap(GetRowSourceCore<T, TArguments>(name, executionContext, parameters), executionContext?.EndWorkToken ?? default), executionContext?.EndWorkToken ?? default);
    }

    private RowSource<T> GetRowSourceCore<T, TArguments>(
        string name,
        SourceExecutionContext executionContext,
        TArguments parameters)
        where TArguments : struct, ISourceArguments
    {
        ArgumentNullException.ThrowIfNull(executionContext);

        return name.ToLowerInvariant() switch
        {
            CommaTable or TabTable or SemicolonTable or DelimitedTable => throw LegacyRowTransferUnsupported(
                executionContext.Plan.Identity,
                name,
                typeof(T)),
            _ => base.GetRowSource<T, TArguments>(name, executionContext, parameters)
        };
    }

    /// <summary>
    ///     Gets a row source that materializes directly into the current query's private row carrier.
    /// </summary>
    public RowSource<TRow> GetQueryScopedRowSource<TRow, TMaterializer, TArguments>(
        string name,
        QueryScopedRowSourceRequest request,
        TArguments parameters)
        where TMaterializer : struct, IQueryRowMaterializer<TRow>
        where TArguments : struct, ISourceArguments
    {
        PathValidator.Validate(name, parameters);
        ArgumentNullException.ThrowIfNull(request);
        var token = request.ExecutionContext.EndWorkToken;
        return Reports.Run(() =>
        {
            var rows = GetQueryScopedRowSourceCore<TRow, TMaterializer, TArguments>(name, request, parameters);
            var plan = request.ExecutionContext.Plan;
            if (plan.AcceptedPredicate is null && plan.AcceptedSkip is null && plan.AcceptedTake is null &&
                plan.AcceptedComputedProjections is not { Count: > 0 } &&
                plan.Properties?.TryGetValue(SeparatedValuesSourceContract.PropertyName, out var property) == true &&
                property is SeparatedValuesSourceContract contract &&
                SeparatedValuesSourcePlanner.ProbeColumn(contract, plan.AcceptedColumns) is { } key)
                return new SeparatedValuesProbeSource<TRow, TMaterializer>(rows, key, token);
            return new SeparatedValuesPartitionSource<TRow, TMaterializer>(rows, token);
        }, token);
    }

    private SeparatedValuesQueryRowSource<TRow, TMaterializer> GetQueryScopedRowSourceCore<TRow, TMaterializer, TArguments>(
        string name,
        QueryScopedRowSourceRequest request,
        TArguments parameters)
        where TMaterializer : struct, IQueryRowMaterializer<TRow>
        where TArguments : struct, ISourceArguments
    {
        ArgumentNullException.ThrowIfNull(request);
        var identity = request.ExecutionContext.Plan.Identity;
        var sourceParameters = ParseParameters(name, parameters);
        return name.ToLowerInvariant() switch
        {
            CommaTable or TabTable or SemicolonTable or DelimitedTable =>
                new SeparatedValuesQueryRowSource<TRow, TMaterializer>(
                    sourceParameters.Path,
                    sourceParameters.Separator,
                    sourceParameters.HasHeader,
                    sourceParameters.SkipLines,
                    request,
                    _modules.ScanPipeline,
                    _modules.DialectResolver.Resolve(
                        sourceParameters.Separator,
                        request.ExecutionContext.SourceRuntimeSettings)),
            _ => throw QueryScopedRowsUnavailable(
                identity,
                request.Shape.Fingerprint,
                $"data source '{name}' is not supported")
        };
    }

    /// <summary>
    ///     Describes the declared or bounded-sample schema for a separated-values file.
    /// </summary>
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
        var sourceParameters = ParseParameters(name, parameters);
        if (!SeparatedValuesQueryMetadata.TryValidateDeclaredColumns(
                context.MetadataContext.AllColumns,
                out var declaredMetadataReason))
            throw MandatoryQueryRowsUnavailable(context.Identity, declaredMetadataReason);

        var separator = sourceParameters.Separator;
        var dialect = _modules.DialectResolver.Resolve(separator, context.MetadataContext.SourceRuntimeSettings);
        var contract = Resolve(
            sourceParameters,
            dialect,
            context.MetadataContext.AllColumns,
            context.MetadataContext.SourceRuntimeSettings,
            context.MetadataContext.EndWorkToken);
        var table = new SeparatedValuesTable(contract.Snapshot, context.MetadataContext);

        if (!SeparatedValuesQueryMetadata.TryCreateForDescriptor(
                contract,
                table.Columns,
                out _,
                out var eligibilityReason))
            throw MandatoryQueryRowsUnavailable(context.Identity, eligibilityReason);

        contract = contract.WithDescriptorColumns(table.Columns);

        _pendingContract.Value = new PendingContract(
            CreateContractKey(sourceParameters, dialect),
            contract);

        return new SourceDescriptor
        {
            Identity = context.Identity,
            Columns = table.Columns,
            PredicateCapabilities = ProviderRegex.PatternCapabilities(table.Columns, column => SeparatedValuesSourcePlanner.IsPatternColumn(contract, column)),
            RowType = typeof(QueryScopedRowContract),
            Diagnostics = contract.Diagnostics,
            ContractDiagnostics = [],
            ComputedProjectionCapabilities = SourceComputedProjectionCapabilities.AllPortable,
            ExecutionPermissions = SourceExecutionPermissions.OrderedPartitions | SourceExecutionPermissions.ExactCount,
            TransferCapabilities = SourceTransferCapabilities.QueryScopedRows |
                                    SourceTransferCapabilities.LogicalScalarReads
        };
    }

    /// <summary>
    ///     Describes optional runtime settings for separated-values sources.
    /// </summary>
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
        var requirements = new List<SourceRuntimeSettingRequirement>
        {
            new SourceRuntimeSettingRequirement(
                SeparatedValuesParallelScanOptions.MaximumParallelismSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Execution,
                "Maximum file-scan parallelism. Missing or 0 selects automatically; 1 forces sequential scanning."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesInferenceOptions.MaximumBytesSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning,
                $"Maximum bytes read while resolving a dynamic schema. Default: {SeparatedValuesInferenceOptions.DefaultMaximumBytes:N0}."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesInferenceOptions.MaximumRowsSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning,
                $"Maximum complete rows inspected while resolving a dynamic schema. Default: {SeparatedValuesInferenceOptions.DefaultMaximumRows:N0}."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning,
                $"Cooperative schema-resolution deadline in milliseconds. Default: {SeparatedValuesInferenceOptions.DefaultMaximumTimeMilliseconds:N0}.")
        };

        if (string.Equals(name, DelimitedTable, StringComparison.OrdinalIgnoreCase))
        {
            requirements.AddRange(
            [
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.QuoteSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Quote character, or 'none'. Default: double quote."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.EscapeSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Quote escape mode: double, backslash, or none."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.WhitespaceSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Whether unquoted field whitespace is preserved or trimmed."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.BlankRecordSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Whether blank records are skipped or emitted."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.CommentPrefixSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Optional UTF-8 prefix for comment records."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.NullTokensSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "JSON array of unquoted null tokens."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.CultureSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Culture used for bounded inference and materializing typed values. Default: invariant."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.RecordEndingsSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                "Record endings: lf_crlf (default) or any."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.MaximumRecordBytesSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                $"Maximum logical record bytes. Default: {SeparatedValuesDialect.DefaultMaximumRecordBytes:N0}."),
            new SourceRuntimeSettingRequirement(
                SeparatedValuesDialect.MaximumBufferedBytesSettingName,
                false,
                false,
                SourceRuntimeSettingPhase.Metadata | SourceRuntimeSettingPhase.Planning | SourceRuntimeSettingPhase.Execution,
                $"Maximum buffered bytes. Default: {SeparatedValuesDialect.DefaultMaximumBufferedBytes:N0}.")
            ]);
        }

        return requirements;
    }

    /// <summary>
    ///     Plans projection, scalar predicate, and safe slicing pushdown.
    /// </summary>
    public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return TryPlanSourceCore(name, request, parameters); }
        catch (Exception error) when (Reports.TryMap(error, request?.CancellationToken ?? default, out var failure)) { throw failure; }
    }

    private SourcePlanResult TryPlanSourceCore(string name, SourcePlanRequest request, params object?[] parameters)
    {
        var sourceParameters = ParseParameters(name, parameters);
        var dialect = _modules.DialectResolver.Resolve(sourceParameters.Separator, request.SourceRuntimeSettings);
        var pending = ConsumePendingContract(sourceParameters, dialect);
        var contract = pending ?? Resolve(sourceParameters, dialect, [], request.SourceRuntimeSettings, default);

        return name.ToLowerInvariant() switch
        {
            CommaTable or TabTable or SemicolonTable or DelimitedTable => SeparatedValuesSourcePlanner.Plan(
                contract,
                request,
                currentSnapshot: pending is null || !contract.HasExactCardinality ||
                    contract.Snapshot.Identity.MatchesCurrentMetadata(sourceParameters.Path, request.CancellationToken)),
            _ => SourcePlanResult.RejectAll(request)
        };
    }

    /// <summary>
    ///     Gets information's about all tables in the schema.
    /// </summary>
    /// <returns>Data sources constructors</returns>
    public override SchemaMethodInfo[] GetConstructors()
    {
        return
        [
            CreateCommaMethodInfo(),
            CreateTabMethodInfo(),
            CreateSemicolonMethodInfo()
        ];
    }

    /// <summary>
    ///     Gets the constructor information for a specific data source method.
    /// </summary>
    /// <param name="methodName">The name of the method to get constructor information for.</param>
    /// <param name="metadataContext">Metadata context.</param>
    /// <returns>An array of SchemaMethodInfo objects representing the method's constructors.</returns>
    public override SchemaMethodInfo[] GetRawConstructors(
        string methodName,
        SourceMetadataContext metadataContext)
    {
        return methodName.ToLowerInvariant() switch
        {
            CommaTable => [CreateCommaMethodInfo()],
            TabTable => [CreateTabMethodInfo()],
            SemicolonTable => [CreateSemicolonMethodInfo()],
            DelimitedTable => [CreateDelimitedMethodInfo()],
            _ => throw new NotSupportedException(
                $"Data source '{methodName}' is not supported by {SchemaName} schema. " +
                $"Available data sources: {CommaTable}, {TabTable}, {SemicolonTable}, {DelimitedTable}")
        };
    }

    /// <summary>
    ///     Gets constructor information for all data source methods.
    /// </summary>
    /// <param name="metadataContext">Metadata context.</param>
    /// <returns>An array of all SchemaMethodInfo objects.</returns>
    public override SchemaMethodInfo[] GetRawConstructors(SourceMetadataContext metadataContext)
    {
        return GetConstructors();
    }

    private ISchemaTable CreateTable(
        string separator,
        SourceMetadataContext metadataContext,
        SourceParameters parameters)
    {
        return new SeparatedValuesTable(
            Resolve(
                parameters,
                _modules.DialectResolver.Resolve(separator, metadataContext.SourceRuntimeSettings),
                metadataContext.AllColumns,
                metadataContext.SourceRuntimeSettings,
                metadataContext.EndWorkToken).Snapshot,
            metadataContext);
    }

    private SeparatedValuesSourceContract Resolve(
        SourceParameters parameters,
        SeparatedValuesDialect dialect,
        IReadOnlyCollection<ISchemaColumn> declaredColumns,
        IReadOnlyDictionary<string, string> runtimeSettings,
        CancellationToken cancellationToken)
    {
        return _modules.SchemaResolver.Resolve(new SeparatedValuesSchemaResolutionRequest(
            parameters.Path,
            ((char)dialect.Separator).ToString(),
            parameters.HasHeader,
            parameters.SkipLines,
            declaredColumns,
            runtimeSettings,
            cancellationToken,
            dialect));
    }

    private SeparatedValuesSourceContract? ConsumePendingContract(
        SourceParameters parameters,
        SeparatedValuesDialect dialect)
    {
        var pending = _pendingContract.Value;
        _pendingContract.Value = null;
        return pending is not null && pending.Key == CreateContractKey(parameters, dialect)
            ? pending.Contract
            : null;
    }

    private static ContractKey CreateContractKey(SourceParameters parameters, SeparatedValuesDialect dialect)
    {
        return new ContractKey(
            Path.GetFullPath(parameters.Path),
            dialect.Fingerprint,
            parameters.HasHeader,
            parameters.SkipLines);
    }

    private static string GetSeparator(string name)
    {
        return name.ToLowerInvariant() switch
        {
            CommaTable => ",",
            TabTable => "\t",
            SemicolonTable => ";",
            _ => throw new NotSupportedException(
                $"Data source '{name}' is not supported by {SchemaName} schema. " +
                $"Available data sources: {CommaTable}, {TabTable}, {SemicolonTable}")
        };
    }

    private static InvalidOperationException QueryScopedRowsUnavailable(
        SourceIdentity identity,
        string fingerprint,
        string reason)
    {
        return new InvalidOperationException(
            $"Separated-values source '{identity.SchemaName}.{identity.MethodName}' " +
            $"(context '{identity.SourceContextId}', alias '{identity.Alias}') cannot materialize " +
            $"query shape '{fingerprint}': {reason}.");
    }

    private static InvalidOperationException MandatoryQueryRowsUnavailable(
        SourceIdentity identity,
        string reason)
    {
        return new InvalidOperationException(
            $"Separated-values source '{identity.SchemaName}.{identity.MethodName}' " +
            $"(context '{identity.SourceContextId}', alias '{identity.Alias}') cannot be described " +
            $"for mandatory query-scoped row transfer: {reason}.");
    }

    private static InvalidOperationException LegacyRowTransferUnsupported(
        SourceIdentity identity,
        string sourceName,
        Type requestedRowType)
    {
        var schemaName = string.IsNullOrWhiteSpace(identity.SchemaName)
            ? SchemaName.ToLowerInvariant()
            : identity.SchemaName;
        var methodName = string.IsNullOrWhiteSpace(identity.MethodName)
            ? sourceName
            : identity.MethodName;
        return new InvalidOperationException(
            $"Separated-values source '{schemaName}.{methodName}' " +
            $"(context '{identity.SourceContextId}', alias '{identity.Alias}') cannot create legacy row type " +
            $"'{requestedRowType}': the core planner selected unsupported legacy row transfer; " +
            "SeparatedValues requires query-scoped row transfer.");
    }

    private static SourceParameters ParseParameters<TArguments>(string name, TArguments parameters)
        where TArguments : struct, ISourceArguments
    {
        var delimited = string.Equals(name, DelimitedTable, StringComparison.OrdinalIgnoreCase);
        var expectedCount = delimited ? 4 : 3;
        if (parameters.Count != expectedCount)
            throw new ArgumentException("Separated-values source arguments do not match the declared constructor.", nameof(parameters));
        var path = parameters.GetValue<string>(0);
        var separator = delimited ? parameters.GetValue<string>(1) : GetSeparator(name);
        var offset = delimited ? 1 : 0;
        var hasHeader = parameters.GetValue<bool>(1 + offset);
        var skipLines = parameters.GetValue<int>(2 + offset);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (delimited)
            ArgumentException.ThrowIfNullOrWhiteSpace(separator);
        _ = SeparatedValuesFormat.GetSeparatorByte(separator);
        ArgumentOutOfRangeException.ThrowIfNegative(skipLines);
        return new SourceParameters(path, separator, hasHeader, skipLines);
    }

    private static SourceParameters ParseParameters(string name, object?[] parameters)
    {
        if (string.Equals(name, DelimitedTable, StringComparison.OrdinalIgnoreCase))
        {
            if (parameters is not [string delimitedPath, string separator, bool delimitedHasHeader, int delimitedSkipLines])
            {
                throw new ArgumentException(
                    "The delimited source requires exactly (string path, string delimiter, bool hasHeader, int skipLines).",
                    nameof(parameters));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(separator);
            _ = SeparatedValuesFormat.GetSeparatorByte(separator);
            ArgumentException.ThrowIfNullOrWhiteSpace(delimitedPath);
            ArgumentOutOfRangeException.ThrowIfNegative(delimitedSkipLines);
            return new SourceParameters(delimitedPath, separator, delimitedHasHeader, delimitedSkipLines);
        }

        if (parameters is not [string path, bool hasHeader, int skipLines])
        {
            throw new ArgumentException(
                "Separated-values sources require exactly (string path, bool hasHeader, int skipLines).",
                nameof(parameters));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(skipLines);
        return new SourceParameters(path, GetSeparator(name), hasHeader, skipLines);
    }

    private static SchemaMethodInfo CreateCommaMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string)),
                ("hasHeader", typeof(bool)),
                ("skipLines", typeof(int))
            ]);

        return new SchemaMethodInfo(CommaTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateTabMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string)),
                ("hasHeader", typeof(bool)),
                ("skipLines", typeof(int))
            ]);

        return new SchemaMethodInfo(TabTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateSemicolonMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string)),
                ("hasHeader", typeof(bool)),
                ("skipLines", typeof(int))
            ]);

        return new SchemaMethodInfo(SemicolonTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateDelimitedMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string)),
                ("delimiter", typeof(string)),
                ("hasHeader", typeof(bool)),
                ("skipLines", typeof(int))
            ]);

        return new SchemaMethodInfo(DelimitedTable, constructorInfo);
    }

    private static MethodsAggregator CreateLibrary()
    {
        var methodsManager = new MethodsManager();
        var library = new SeparatedValuesLibrary();

        methodsManager.RegisterLibraries(library);

        return new MethodsAggregator(methodsManager);
    }

    private readonly record struct SourceParameters(string Path, string Separator, bool HasHeader, int SkipLines);

    private readonly record struct ContractKey(string Path, string DialectFingerprint, bool HasHeader, int SkipLines);

    private sealed record PendingContract(ContractKey Key, SeparatedValuesSourceContract Contract);
}
