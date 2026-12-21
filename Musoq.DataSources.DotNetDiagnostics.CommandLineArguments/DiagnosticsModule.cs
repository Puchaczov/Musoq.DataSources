using System.Text.Json;
using Musoq.CommandLine;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.CommandLineArguments;

public sealed class DiagnosticsModule : ICommandModule
{
    public CommandModuleDescriptor Descriptor { get; } = new("musoq.datasource.dotnet", "1.0.0-alpha.1");

    private static async ValueTask<int> Handle(TextWriter error, Func<Task<int>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or InvalidDataException
                        or ArgumentException
                        or UnauthorizedAccessException
                        or Microsoft.Data.Sqlite.SqliteException
                        or Microsoft.Diagnostics.Runtime.ClrDiagnosticsException
                        or BadImageFormatException
                        or FormatException
            )
        {
            // Parser and filesystem exceptions may contain application data or paths.
            var message = ex switch
            {
                ArgumentException
                {
                    Message: "Supply --output <path.midx>."
                        or "Use --payload provider:event:field."
                        or "Use a .midx output path."
                        or "Index the original capture."
                        or "Choose a different output file."
                        or "Use --preset full or profile."
                        or "The profile preset requires a .nettrace capture."
                } => ex.Message,
                FileNotFoundException => "Capture file not found.",
                IOException { Message: "Output exists. Choose another file or use --overwrite." } =>
                    ex.Message,
                UnauthorizedAccessException => "Check access to the capture and output directory.",
                _ =>
                    "Cannot process this capture. Check the input format, matching runtime and output directory.",
            };
            await error.WriteLineAsync(message);
            return 1;
        }
    }

    public void Configure(CommandModuleBuilder module)
    {
        module.Contribute(CommandMountId.Root, root => root.Command("dotnet", group =>
            {
                group.Description("Inspect .NET diagnostic captures.");
                group.NonExecutable();
                group.Command("index", command =>
                {
                    command.Description(
                        "Build a reusable local .midx from a .nettrace or managed heap dump."
                    );
                    var input = command
                        .Argument<string>("path")
                        .Description("Local diagnostic artifact path.")
                        .CompleteFiles();
                    var output = command
                        .Option<string?>("--output", null)
                        .Description("Destination .midx path.");
                    var overwrite = command
                        .Flag("--overwrite")
                        .Description("Replace an existing index after success.");
                    var preset = command.Option("--preset", "full")
                        .Description("Index all relations (full) or profiling observations (profile).");
                    var field = command
                        .OptionList<string>("--payload")
                        .Description("Include provider:event:field. Repeat for more fields.");
                    command.HandleWithContext(
                        (context, token) => Handle(context.StandardError, async () =>
                            {
                                var path = input.Get(context.Values);
                                var target = output.Get(context.Values)
                                    ?? throw new ArgumentException("Supply --output <path.midx>.");
                                var selections = field.Get(context.Values).Select(value => value.Split(':') switch
                                {
                                    [var p, var e, var f]
                                        when p.Length > 0 && e.Length > 0 && f.Length > 0 =>
                                        new Selection(p, e, f),
                                    _ => throw new ArgumentException(
                                        "Use --payload provider:event:field."
                                    ),
                                }).Distinct().ToArray();
                                var profile = preset.Get(context.Values) switch
                                {
                                    "full" => false,
                                    "profile" => true,
                                    _ => throw new ArgumentException("Use --preset full or profile."),
                                };
                                var payloads = Store.IndexSelected(
                                    path,
                                    target,
                                    overwrite.Get(context.Values),
                                    selections,
                                    token,
                                    profile
                                );
                                await context.StandardOutput.WriteLineAsync(
                                    JsonSerializer.Serialize(
                                        new { output = target, version = profile ? Store.ProfileVersion : Store.Version, payloads }
                                    )
                                );
                                return 0;
                            })
                    );
                });
                group.Command("inspect", command =>
                {
                    command.Description("Read capture metadata and available measurements.");
                    var path = command
                        .Argument<string>("path")
                        .Description("Local diagnostic artifact path.")
                        .CompleteFiles();
                    command.HandleWithContext(
                        (context, token) => Handle(context.StandardError, async () =>
                            {
                                using var db = Store.Read(path.Get(context.Values), token);
                                var info = new
                                {
                                    fingerprint = db.Fingerprint,
                                    preset = db.Profile ? "profile" : "full",
                                    retained = db.Retained,
                                    markerEventsOnly = db.Profile && db.IncludeMarkers,
                                    counts = db.Counts(),
                                    payloads = db.Coverage,
                                    traces = db.Rows<TraceRow>(Relation.Find("traces")),
                                    heaps = db.Rows<HeapRow>(Relation.Find("heaps")),
                                    diagnostics = db.Rows<DiagnosticRow>(
                                        Relation.Find("diagnostics")
                                    ),
                                };
                                await context.StandardOutput.WriteLineAsync(
                                    JsonSerializer.Serialize(info)
                                );
                                return 0;
                            })
                    );
                });
            }));
    }
}
