using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Musoq.DataSources.Common;
using Musoq.DataSources.Os.Compare.Directories;
using Musoq.DataSources.Os.Directories;
using Musoq.DataSources.Os.Dlls;
using Musoq.DataSources.Os.Files;
using Musoq.DataSources.Os.Metadata;
using Musoq.DataSources.Os.Process;
using Musoq.DataSources.Os.Runtime;
using Musoq.DataSources.Os.Zip;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Managers;
using Musoq.Schema.Optimization;
using Musoq.Schema.Reflection;

namespace Musoq.DataSources.Os;

/// <description>
///     Recognized datasource failures provide structured errors with suggested fixes; supported fallbacks report non-throwing warnings.
///     Filesystem path arguments reject control characters and characters invalid on the current operating system.
///     Provides schema to work with operating system abstractions
/// </description>
/// <short-description>
///     Provides schema to work with operating system abstractions
/// </short-description>
/// <project-url>https://github.com/Puchaczov/Musoq.DataSources</project-url>
public class OsSchema : SchemaBase
{
    internal static readonly ProviderDiagnostics Reports = new("OS", fileSystem: true, classify: OsDiagnostics.Map);

    private static readonly FileSystemPathValidator PathValidator = new(
        new Dictionary<string, FileSystemPathValidator.Argument[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["file"] = [new(0, "path")],
            ["files"] = [new(0, "directory")],
            ["directories"] = [new(0, "directory")],
            ["zip"] = [new(0, "path")],
            ["dlls"] = [new(0, "path")],
            ["dirscompare"] = [new(0, "sourceDirectory"), new(1, "destinationDirectory")],
            ["pathinfo"] = [new(0, "path")],
            ["metadata"] = [new(0, "directoryOrFile", 1), new(0, "pathDirectoryOrFile", 2), new(0, "directory", 3)]
        }, provider: "OS");

    private const string SchemaName = "os";
    private const string DirectoriesTable = "directories";
    private const string FileTable = "file";
    private const string FilesTable = "files";
    private const string DllsTable = "dlls";
    private const string ZipTable = "zip";
    private const string ProcessesName = "processes";
    private const string DirsCompare = "dirscompare";
    private const string Metadata = "metadata";
    private const string Cultures = "cultures";
    private const string CurrentCulture = "currentculture";
    private const string Encodings = "encodings";
    private const string TimeZones = "timezones";
    private const string Runtime = "runtime";
    private const string Drives = "drives";
    private const string SpecialFolders = "specialfolders";
    private const string FileAttributes = "fileattributes";
    private const string EnvironmentVariables = "environmentvariables";
    private const string PathInfo = "pathinfo";

    private static readonly SchemaMethodRegistration[] MethodRegistrations =
    [
        new(FileTable, static () => [CreateFileMethodInfo()]),
        new(FilesTable, static () => [CreateFilesMethodInfo()]),
        new(DirectoriesTable, static () => [CreateDirectoriesMethodInfo()]),
        new(ZipTable, static () => [CreateZipMethodInfo()]),
        new(ProcessesName, static () => [CreateProcessesMethodInfo()]),
        new(DllsTable, static () => [CreateDllsMethodInfo()]),
        new(DirsCompare, static () => [CreateDirsCompareMethodInfo()]),
        new(Cultures, static () => [CreateCulturesMethodInfo()]),
        new(CurrentCulture, static () => [CreateCurrentCultureMethodInfo()]),
        new(Encodings, static () => [CreateEncodingsMethodInfo()]),
        new(TimeZones, static () => [CreateTimeZonesMethodInfo()]),
        new(Runtime, static () => [CreateRuntimeMethodInfo()]),
        new(Drives, static () => [CreateDrivesMethodInfo()]),
        new(SpecialFolders, static () => [CreateSpecialFoldersMethodInfo()]),
        new(FileAttributes, static () => [CreateFileAttributesMethodInfo()]),
        new(EnvironmentVariables, static () => [CreateEnvironmentVariablesMethodInfo()]),
        new(PathInfo, static () => [CreatePathInfoMethodInfo()]),
        new(Metadata, CreateMetadataMethodInfos)
    ];

    private static readonly IReadOnlyDictionary<string, SchemaMethodRegistration> MethodRegistrationsByName =
        MethodRegistrations.ToDictionary(
            static registration => registration.Name,
            static registration => registration,
            StringComparer.OrdinalIgnoreCase);

    /// <virtual-constructors>
    ///     <virtual-constructor>
    ///         <virtual-param name="sourceDirectory" kind="path" relative-to="invocation-directory">First directory</virtual-param>
    ///         <virtual-param name="destinationDirectory" kind="path" relative-to="invocation-directory">Second directory</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.dirscompare(string sourceDirectory, string destinationDirectory)</from>
    ///                 <description>Compares two directories</description>
    ///                 <columns>
    ///                     <column name="SourceFile" type="ExtendedFileInfo">Source file</column>
    ///                     <column name="DestinationFile" type="ExtendedFileInfo">Destination file</column>
    ///                     <column name="State" type="string">The Same / Modified / Added / Removed</column>
    ///                     <column name="SourceRoot" type="DirectoryInfo">Source directory</column>
    ///                     <column name="DestinationRoot" type="DirectoryInfo">Destination directory</column>
    ///                     <column name="SourceFileRelative" type="string">Relative path to source file</column>
    ///                     <column name="DestinationFileRelative" type="string">Relative path to destination file</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="directory" kind="path" relative-to="invocation-directory">Directory path</virtual-param>
    ///         <virtual-param name="useSubdirectories">Move through subfolders</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.directories(string directory, bool useSubdirectories)</from>
    ///                 <description>Gets the directories</description>
    ///                 <columns>
    ///                     <column name="FullName" type="string">Full name of the directory</column>
    ///                     <column name="Attributes" type="FileAttributes">Directory attributes</column>
    ///                     <column name="CreationTime" type="DateTime">Creation time</column>
    ///                     <column name="CreationTimeUtc" type="DateTime">Creation time in UTC</column>
    ///                     <column name="LastAccessTime" type="DateTime">Last access time</column>
    ///                     <column name="LastAccessTimeUtc" type="DateTime">Last access time in UTC</column>
    ///                     <column name="LastWriteTime" type="DateTime">Last write time</column>
    ///                     <column name="LastWriteTimeUtc" type="DateTime">Last write time in UTC</column>
    ///                     <column name="Exists" type="bool">Determine does the directory exists</column>
    ///                     <column name="Extension" type="string">Gets the extension part of the file name</column>
    ///                     <column name="LastAccessTime" type="DateTime">
    ///                         Gets the time the current file or directory was last
    ///                         accessed
    ///                     </column>
    ///                     <column name="LastAccessTimeUtc" type="DateTime">
    ///                         Gets the time, in coordinated universal time
    ///                         (UTC), that the current file or directory was last accessed
    ///                     </column>
    ///                     <column name="Name" type="string">Gets the directory name</column>
    ///                     <column name="LastWriteTime" type="DateTime">
    ///                         Gets the date when the file or directory was written
    ///                         to
    ///                     </column>
    ///                     <column name="Parent" type="DirectoryInfo">Gets the parent directory</column>
    ///                     <column name="Root" type="DirectoryInfo">Gets the root directory</column>
    ///                     <column name="DirectoryInfo" type="DirectoryInfo">Gets raw DirectoryInfo</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to dll</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.dlls(string path)</from>
    ///                 <description>Gets the dlls</description>
    ///                 <columns>
    ///                     <column name="FileInfo" type="FileInfo">Gets the metadata about the DLL file</column>
    ///                     <column name="Assembly" type="Assembly">Gets the Assembly object</column>
    ///                     <column name="Version" type="FileVersionInfo">Gets the assembly version</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to dll</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.dlls(string path)</from>
    ///                 <description>Gets the dlls</description>
    ///                 <columns>
    ///                     <column name="FileInfo" type="FileInfo">Gets the metadata about the DLL file</column>
    ///                     <column name="Assembly" type="Assembly">Gets the Assembly object</column>
    ///                     <column name="Version" type="FileVersionInfo">Gets the assembly version</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to file</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.file(string path)</from>
    ///                 <description>Gets metadata for a single file</description>
    ///                 <columns>
    ///                     <column name="Name" type="string">Name of the file</column>
    ///                     <column name="FileName" type="string">Name of the file</column>
    ///                     <column name="CreationTime" type="DateTime">Creation time</column>
    ///                     <column name="CreationTimeUtc" type="DateTime">Creation time in UTC</column>
    ///                     <column name="LastAccessTime" type="DateTime">Last access time</column>
    ///                     <column name="LastAccessTimeUtc" type="DateTime">Last access time in UTC</column>
    ///                     <column name="LastWriteTime" type="DateTime">Last write time</column>
    ///                     <column name="LastWriteTimeUtc" type="DateTime">Last write time in UTC</column>
    ///                     <column name="Extension" type="string">Gets the extension part of the file name</column>
    ///                     <column name="FullPath" type="string">Gets the full path of file</column>
    ///                     <column name="DirectoryName" type="string">Gets the directory name</column>
    ///                     <column name="DirectoryPath" type="string">Gets the directory path</column>
    ///                     <column name="Exists" type="bool">Determine whether file exists or not</column>
    ///                     <column name="IsReadOnly" type="bool">Determine whether the file is readonly</column>
    ///                     <column name="Length" type="long">Gets the length of file</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="directory" kind="path" relative-to="invocation-directory">Path to directory</virtual-param>
    ///         <virtual-param name="useSubdirectories">Move through subfolders</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.files(string directory, bool useSubdirectories)</from>
    ///                 <description>Gets the files</description>
    ///                 <columns>
    ///                     <column name="Name" type="string">Name of the file</column>
    ///                     <column name="FileName" type="string">Name of the file</column>
    ///                     <column name="CreationTime" type="DateTime">Creation time</column>
    ///                     <column name="CreationTimeUtc" type="DateTime">Creation time in UTC</column>
    ///                     <column name="LastAccessTime" type="DateTime">Last access time</column>
    ///                     <column name="LastAccessTimeUtc" type="DateTime">Last access time in UTC</column>
    ///                     <column name="LastWriteTime" type="DateTime">Last write time</column>
    ///                     <column name="LastWriteTimeUtc" type="DateTime">Last write time in UTC</column>
    ///                     <column name="Extension" type="string">Gets the extension part of the file name</column>
    ///                     <column name="FullPath" type="string">Gets the full path of file</column>
    ///                     <column name="DirectoryName" type="string">Gets the directory name</column>
    ///                     <column name="DirectoryPath" type="string">Gets the directory path</column>
    ///                     <column name="Exists" type="bool">Determine whether file exists or not</column>
    ///                     <column name="IsReadOnly" type="bool">Determine whether the file is readonly</column>
    ///                     <column name="Length" type="long">Gets the length of file</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <examples>
    ///             <example>
    ///                 <from>os.processes()</from>
    ///                 <description>Gets the processes</description>
    ///                 <columns>
    ///                     <column name="BasePriority" type="int">Gets the base priority of associated process</column>
    ///                     <column name="EnableRaisingEvents" type="bool">
    ///                         Gets whether the exited event should be raised when
    ///                         the process terminates
    ///                     </column>
    ///                     <column name="ExitCode" type="int">Gets the value describing process termination</column>
    ///                     <column name="ExitTime" type="DateTime">Exit time in UTC</column>
    ///                     <column name="Handle" type="IntPtr">Gets the native handle of the associated process</column>
    ///                     <column name="HandleCount" type="int">Gets the number of handles opened by the process</column>
    ///                     <column name="HasExited" type="bool">
    ///                         Gets a value indicating whether the associated process has
    ///                         been terminated
    ///                     </column>
    ///                     <column name="Id" type="int">Gets the unique identifier for the associated process</column>
    ///                     <column name="MachineName" type="string">
    ///                         Gets the name of the computer the associated process is
    ///                         running on
    ///                     </column>
    ///                     <column name="MainWindowTitle" type="string">Gets the caption of the main window of the process</column>
    ///                     <column name="PagedMemorySize64" type="long">
    ///                         Gets a value indicating whether the user interface of
    ///                         the process is responding
    ///                     </column>
    ///                     <column name="ProcessName" type="string">
    ///                         The name that the system uses to identify the process to
    ///                         the user
    ///                     </column>
    ///                     <column name="ProcessorAffinity" type="IntPtr?">
    ///                         Gets the processors on which the threads in this
    ///                         process can be scheduled to run
    ///                     </column>
    ///                     <column name="Responding" type="bool">
    ///                         Gets a value indicating whether the user interface of the
    ///                         process is responding
    ///                     </column>
    ///                     <column name="StartTime" type="DateTime">Gets the time that the associated process was started</column>
    ///                     <column name="TotalProcessorTime" type="TimeSpan">Gets the total processor time for this process</column>
    ///                     <column name="UserProcessorTime" type="TimeSpan">Gets the user processor time for this process</column>
    ///                     <column name="Directory" type="string">Gets the directory of the process</column>
    ///                     <column name="FileName" type="string">Gets the filename of the process</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to zip file</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.zip(string path)</from>
    ///                 <description>Gets the zip files</description>
    ///                 <columns>
    ///                     <column name="Name" type="string">Gets the file name of the entry in the zip archive</column>
    ///                     <column name="FullName" type="string">Gets the relative path of the entry in the zip archive</column>
    ///                     <column name="CompressedLength" type="long">
    ///                         Gets the compressed size of the entry in the zip
    ///                         archive
    ///                     </column>
    ///                     <column name="LastWriteTime" type="DateTimeOffset">
    ///                         Gets the last time the entry in the zip archive
    ///                         was changed
    ///                     </column>
    ///                     <column name="Length" type="long">Gets the uncompressed size of the entry in the zip archive</column>
    ///                     <column name="IsDirectory" type="bool">Determine whether the entry is a directory</column>
    ///                     <column name="Level" type="int">Gets the nesting level</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="directoryOrFile" kind="path" relative-to="invocation-directory">Path to file</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.metadata(string directoryOrFile)</from>
    ///                 <description>Gets the metadata for file or for files within the directory</description>
    ///                 <columns>
    ///                     <column name="FullName" type="string">Gets the full path of the file</column>
    ///                     <column name="DirectoryName" type="string">Gets the directory the metadata resides in</column>
    ///                     <column name="TagName" type="string">Gets the tag name</column>
    ///                     <column name="Description" type="string">Gets the description</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="pathDirectoryOrFile" kind="path" relative-to="invocation-directory">Path to file</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.metadata(string pathDirectoryOrFile, bool throwOnMetadataReadError)</from>
    ///                 <description>Gets the metadata for files within directories</description>
    ///                 <columns>
    ///                     <column name="FullName" type="string">Gets the full path of the file</column>
    ///                     <column name="DirectoryName" type="string">Gets the directory the metadata resides in</column>
    ///                     <column name="TagName" type="string">Gets the tag name</column>
    ///                     <column name="Description" type="string">Gets the description</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="directory" kind="path" relative-to="invocation-directory">Path to file</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.metadata(string directory, bool useSubDirectories, bool throwOnMetadataReadError)</from>
    ///                 <description>Gets the metadata for files within directories</description>
    ///                 <columns>
    ///                     <column name="FullName" type="string">Gets the full path of the file</column>
    ///                     <column name="DirectoryName" type="string">Gets the directory the metadata resides in</column>
    ///                     <column name="TagName" type="string">Gets the tag name</column>
    ///                     <column name="Description" type="string">Gets the description</column>
    ///                 </columns>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <examples>
    ///             <example>
    ///                 <from>os.cultures()</from>
    ///                 <description>Lists cultures available to the current .NET runtime process</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.currentculture()</from>
    ///                 <description>Shows current culture and formatting defaults</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.encodings()</from>
    ///                 <description>Lists text encodings available to the current .NET runtime process</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.timezones()</from>
    ///                 <description>Lists system time zones</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.runtime()</from>
    ///                 <description>Shows safe runtime and operating system facts</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.drives()</from>
    ///                 <description>Lists drives without enumerating their contents</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.specialfolders()</from>
    ///                 <description>Lists special folder names and paths</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.fileattributes()</from>
    ///                 <description>Lists file attribute enum values</description>
    ///             </example>
    ///             <example>
    ///                 <from>os.environmentvariables()</from>
    ///                 <description>Lists environment variable names without values</description>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    ///     <virtual-constructor>
    ///         <virtual-param name="path" kind="path" relative-to="invocation-directory">Path to a file or directory</virtual-param>
    ///         <examples>
    ///             <example>
    ///                 <from>os.pathinfo(string path)</from>
    ///                 <description>Shows safe metadata for one path</description>
    ///             </example>
    ///         </examples>
    ///     </virtual-constructor>
    /// </virtual-constructors>
    public OsSchema()
        : base(SchemaName, CreateLibrary())
    {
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
        params object[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return GetTableByNameCore(name, metadataContext, parameters); }
        catch (Exception error) when (Reports.TryMap(error, metadataContext?.EndWorkToken ?? default, out var failure)) { throw failure; }
    }

    private ISchemaTable GetTableByNameCore(
        string name,
        SourceMetadataContext metadataContext,
        params object[] parameters)
    {
        switch (name.ToLowerInvariant())
        {
            case FileTable:
            case FilesTable:
                return new FilesBasedTable();
            case DirectoriesTable:
                return new DirectoriesBasedTable();
            case ZipTable:
                return new ZipBasedTable();
            case ProcessesName:
                return new ProcessBasedTable();
            case DllsTable:
                return new DllBasedTable();
            case DirsCompare:
                return new DirsCompareBasedTable();
            case Metadata:
                return new MetadataTable();
            case Cultures:
                return new CulturesTable();
            case CurrentCulture:
                return new CurrentCultureTable();
            case Encodings:
                return new EncodingsTable();
            case TimeZones:
                return new TimeZonesTable();
            case Runtime:
                return new RuntimeTable();
            case Drives:
                return new DrivesTable();
            case SpecialFolders:
                return new SpecialFoldersTable();
            case FileAttributes:
                return new FileAttributesTable();
            case EnvironmentVariables:
                return new EnvironmentVariablesTable();
            case PathInfo:
                return new PathInfoTable();
        }

        throw new NotSupportedException($"Unsupported table {name}.");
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
        return PatternSourcePlan.Read(executionContext, inner => ReadWithoutPatterns<T, TArguments>(name, inner, parameters), OsNativePatterns.Columns(name));
    }

    private RowSource<T> ReadWithoutPatterns<T, TArguments>(
        string name,
        SourceExecutionContext executionContext,
        TArguments parameters)
        where TArguments : struct, ISourceArguments
    {
        switch (name.ToLowerInvariant())
        {
            case FileTable:
                return EnsureSourceType<T, FileEntity>(
                    name,
                    new FileSource(parameters.GetValue<string>(0), executionContext));
            case FilesTable:
                return EnsureSourceType<T, FileEntity>(
                    name,
                    new FilesSource(parameters.GetValue<string>(0), parameters.GetValue<bool>(1), executionContext));
            case DirectoriesTable:
                return EnsureSourceType<T, DirectoryEntity>(
                    name,
                    new DirectoryEntitiesSource(parameters.GetValue<string>(0), parameters.GetValue<bool>(1), executionContext));
            case ZipTable:
                return EnsureSourceType<T, ZipEntryEntity>(
                    name,
                    new ZipSource(parameters.GetValue<string>(0), executionContext));
            case ProcessesName:
                return EnsureSourceType<T, ProcessEntity>(
                    name,
                    new ProcessesSource(executionContext));
            case DllsTable:
                return EnsureSourceType<T, DllInfo>(
                    name,
                    new DllSource(parameters.GetValue<string>(0), parameters.GetValue<bool>(1), executionContext));
            case DirsCompare:
                return EnsureSourceType<T, CompareDirectoriesResult>(
                    name,
                    new CompareDirectoriesSource(parameters.GetValue<string>(0), parameters.GetValue<string>(1), executionContext));
            case Cultures:
                return EnsureSourceType<T, CultureEntity>(
                    name,
                    new CulturesSource(executionContext));
            case CurrentCulture:
                return EnsureSourceType<T, CurrentCultureEntity>(
                    name,
                    new CurrentCultureSource(executionContext));
            case Encodings:
                return EnsureSourceType<T, EncodingEntity>(
                    name,
                    new EncodingsSource(executionContext));
            case TimeZones:
                return EnsureSourceType<T, TimeZoneEntity>(
                    name,
                    new TimeZonesSource(executionContext));
            case Runtime:
                return EnsureSourceType<T, RuntimeEntity>(
                    name,
                    new RuntimeSource(executionContext));
            case Drives:
                return EnsureSourceType<T, DriveEntity>(
                    name,
                    new DrivesSource(executionContext));
            case SpecialFolders:
                return EnsureSourceType<T, SpecialFolderEntity>(
                    name,
                    new SpecialFoldersSource(executionContext));
            case FileAttributes:
                return EnsureSourceType<T, FileAttributeEntity>(
                    name,
                    new FileAttributesSource(executionContext));
            case EnvironmentVariables:
                return EnsureSourceType<T, EnvironmentVariableEntity>(
                    name,
                    new EnvironmentVariablesSource(executionContext));
            case PathInfo:
                return EnsureSourceType<T, PathInfoEntity>(
                    name,
                    new PathInfoSource(parameters.GetValue<string>(0), executionContext));
            case Metadata:
                return EnsureSourceType<T, MetadataEntity>(name, CreateMetadataSource(executionContext, parameters));
        }

        throw new NotSupportedException($"Unsupported row source {name}");
    }

    /// <summary>
    ///     Gets the raw constructors for a specific method.
    /// </summary>
    /// <param name="methodName">The name of the method</param>
    /// <param name="metadataContext">Metadata context</param>
    /// <returns>Array of SchemaMethodInfo objects describing the method signatures</returns>
    private static MetadataSource CreateMetadataSource<TArguments>(SourceExecutionContext context, TArguments parameters)
        where TArguments : struct, ISourceArguments
    {
        if (parameters.Count is < 1 or > 3)
            throw new NotSupportedException($"Unsupported parameters for metadata source {Metadata}");
        var path = parameters.GetValue<string>(0);
        if (parameters.Count == 3)
            return new MetadataSource(path, null, parameters.GetValue<bool>(1),
                MetadataSource.PathType.MustBeDirectory, parameters.GetValue<bool>(2), context);
        var isDirectory = Directory.Exists(path);
        var directoryPath = isDirectory ? path : Path.GetDirectoryName(path) ??
            throw new NotSupportedException($"Unsupported parameters for metadata source {Metadata}");
        var fileName = isDirectory ? null : Path.GetFileName(path);
        var throwOnReadError = parameters.Count == 1 || parameters.GetValue<bool>(1);
        return new MetadataSource(directoryPath, fileName, false, MetadataSource.PathType.DirectoryOrFile,
            throwOnReadError, context);
    }

    public override SchemaMethodInfo[] GetRawConstructors(
        string methodName,
        SourceMetadataContext metadataContext)
    {
        if (MethodRegistrationsByName.TryGetValue(methodName, out var registration))
            return registration.CreateConstructors();

        throw new NotSupportedException(
            $"Data source '{methodName}' is not supported by {SchemaName} schema. " +
            $"Available data sources: {string.Join(", ", MethodRegistrations.Select(static item => item.Name))}");
    }

    /// <summary>
    ///     Gets the raw constructors for all methods in the schema.
    /// </summary>
    /// <param name="metadataContext">Metadata context</param>
    /// <returns>Array of SchemaMethodInfo objects for all data source methods</returns>
    public override SchemaMethodInfo[] GetRawConstructors(SourceMetadataContext metadataContext)
    {
        return GetConstructors();
    }

    public override SourceDescriptor DescribeSource(
        string name,
        SourceDescribeContext context,
        params object[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return DescribeSourceCore(name, context, parameters); }
        catch (Exception error) when (Reports.TryMap(error, context?.MetadataContext?.EndWorkToken ?? default, out var failure)) { throw failure; }
    }

    private SourceDescriptor DescribeSourceCore(
        string name,
        SourceDescribeContext context,
        params object[] parameters)
    {
        var table = GetTableByName(name, context.MetadataContext, parameters);

        return new SourceDescriptor
        {
            Identity = context.Identity,
            Columns = table.Columns,
            ExecutionPermissions = name.Equals(FilesTable, StringComparison.OrdinalIgnoreCase)
                ? SourceExecutionPermissions.ConcurrentRowProcessing
                : SourceExecutionPermissions.None,
            PredicateCapabilities = OsPatternColumns.Get(name)?.Capabilities(table.Columns) ?? SourcePredicateCapabilities.None,
            RowType = table.Metadata.TableEntityType,
            Diagnostics = [],
            ContractDiagnostics = []
        };
    }

    public override IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettings(
        string name,
        SourceRuntimeSettingsDescribeContext context,
        params object[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return DescribeSourceRuntimeSettingsCore(name, context, parameters); }
        catch (Exception error) when (Reports.TryMap(error, default, out var failure)) { throw failure; }
    }

    private IReadOnlyList<SourceRuntimeSettingRequirement> DescribeSourceRuntimeSettingsCore(
        string name,
        SourceRuntimeSettingsDescribeContext context,
        params object[] parameters)
    {
        return [];
    }

    public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
    {
        PathValidator.Validate(name, parameters);
        try { return TryPlanSourceCore(name, request, parameters); }
        catch (Exception error) when (Reports.TryMap(error, request?.CancellationToken ?? default, out var failure)) { throw failure; }
    }

    private SourcePlanResult TryPlanSourceCore(string name, SourcePlanRequest request, params object[] parameters)
    {
        return PatternSourcePlan.Plan(request, OsPatternColumns.Get(name), inner => PlanWithoutPatterns(name, inner, parameters));
    }

    private SourcePlanResult PlanWithoutPatterns(string name, SourcePlanRequest request, params object[] parameters)
    {
        return OsSourcePlanner.Plan(name, request);
    }

    /// <summary>
    ///     Gets constructors for all methods in the schema.
    /// </summary>
    /// <returns>Array of SchemaMethodInfo objects for all data source methods</returns>
    public override SchemaMethodInfo[] GetConstructors()
    {
        return MethodRegistrations
            .SelectMany(static registration => registration.CreateConstructors())
            .ToArray();
    }

    private static SchemaMethodInfo CreateFilesMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("directory", typeof(string)),
                ("useSubdirectories", typeof(bool))
            ]);

        return new SchemaMethodInfo(FilesTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateFileMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string))
            ]);

        return new SchemaMethodInfo(FileTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateDirectoriesMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("directory", typeof(string)),
                ("useSubdirectories", typeof(bool))
            ]);

        return new SchemaMethodInfo(DirectoriesTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateZipMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string))
            ]);

        return new SchemaMethodInfo(ZipTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateProcessesMethodInfo()
    {
        return new SchemaMethodInfo(ProcessesName, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateDllsMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string)),
                ("useSubdirectories", typeof(bool))
            ]);

        return new SchemaMethodInfo(DllsTable, constructorInfo);
    }

    private static SchemaMethodInfo CreateDirsCompareMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("sourceDirectory", typeof(string)),
                ("destinationDirectory", typeof(string))
            ]);

        return new SchemaMethodInfo(DirsCompare, constructorInfo);
    }

    private static SchemaMethodInfo CreateCulturesMethodInfo()
    {
        return new SchemaMethodInfo(Cultures, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateCurrentCultureMethodInfo()
    {
        return new SchemaMethodInfo(CurrentCulture, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateEncodingsMethodInfo()
    {
        return new SchemaMethodInfo(Encodings, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateTimeZonesMethodInfo()
    {
        return new SchemaMethodInfo(TimeZones, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateRuntimeMethodInfo()
    {
        return new SchemaMethodInfo(Runtime, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateDrivesMethodInfo()
    {
        return new SchemaMethodInfo(Drives, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateSpecialFoldersMethodInfo()
    {
        return new SchemaMethodInfo(SpecialFolders, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateFileAttributesMethodInfo()
    {
        return new SchemaMethodInfo(FileAttributes, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreateEnvironmentVariablesMethodInfo()
    {
        return new SchemaMethodInfo(EnvironmentVariables, new ConstructorInfo(null!, false, []));
    }

    private static SchemaMethodInfo CreatePathInfoMethodInfo()
    {
        var constructorInfo = new ConstructorInfo(
            null!,
            false,
            [
                ("path", typeof(string))
            ]);

        return new SchemaMethodInfo(PathInfo, constructorInfo);
    }

    private static SchemaMethodInfo[] CreateMetadataMethodInfos()
    {
        var metadataInfo1 = new ConstructorInfo(
            null!,
            false,
            [
                ("directoryOrFile", typeof(string))
            ]
        );

        var metadataInfo2 = new ConstructorInfo(
            null!,
            false,
            [
                ("pathDirectoryOrFile", typeof(string)),
                ("throwOnMetadataReadError", typeof(bool))
            ]
        );

        var metadataInfo3 = new ConstructorInfo(
            null!,
            false,
            [
                ("directory", typeof(string)),
                ("useSubDirectories", typeof(bool)),
                ("throwOnMetadataReadError", typeof(bool))
            ]
        );

        return
        [
            new SchemaMethodInfo(Metadata, metadataInfo1),
            new SchemaMethodInfo(Metadata, metadataInfo2),
            new SchemaMethodInfo(Metadata, metadataInfo3)
        ];
    }

    private static MethodsAggregator CreateLibrary()
    {
        var methodsManager = new MethodsManager();
        var library = new OsLibrary();

        methodsManager.RegisterLibraries(library);

        return new MethodsAggregator(methodsManager);
    }

    private sealed record SchemaMethodRegistration(
        string Name,
        Func<SchemaMethodInfo[]> CreateConstructors);
}
