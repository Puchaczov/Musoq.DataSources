using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Musoq.CommandLine;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.Tests;

[TestClass]
public sealed class ModuleTests
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("diagnostics-cli-");

    private string PathOf(string name) => Path.Combine(folder.FullName, name);

    [TestCleanup]
    public void Cleanup() => folder.Delete(true);

    [TestMethod]
    public void CommandModuleMatchesDatasourceVersion()
    {
        var expected = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Datasource.xml"))
            .Descendants("Version").Single().Value;
        using var manifest = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CommandLineModule.package.json"))
        );
        var assembly = typeof(DiagnosticsModule).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.AreEqual(expected, version.Split('+')[0]);
        Assert.AreEqual(expected, manifest.RootElement.GetProperty("moduleVersion").GetString());
        Assert.AreEqual(expected, new DiagnosticsModule().Descriptor.Version.ToString());
    }

    private static async Task<(int Exit, string Output, string Error)> Run(params string[] args)
    {
        var builder = CommandLineApplication.CreateBuilder("musoq");
        builder.AddModule(new DiagnosticsModule());
        var app = builder.Build();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = await app.RunAsync(
            ["dotnet", .. args],
            new CommandLineRunContext(new CommandLinePresentationContext(output, error))
        );
        return (result.ExitCode, output.ToString(), error.ToString());
    }

    [DataTestMethod]
    [DataRow("index", "--preset")]
    [DataRow("index", "--output")]
    [DataRow("index", "--payload")]
    [DataRow("index", "--overwrite")]
    [DataRow("inspect", "path")]
    public async Task Help(string command, string term)
    {
        var r = await Run(command, "--help");
        Assert.AreEqual(0, r.Exit, r.Error);
        StringAssert.Contains(r.Output, term);
        Assert.AreEqual("", r.Error);
    }

    [DataTestMethod]
    [DataRow("inspect")]
    [DataRow("index")]
    [DataRow("missing")]
    [DataRow("inspect x --unknown")]
    [DataRow("index x --output")]
    [DataRow("index x --payload")]
    public async Task ParserRejects(string input)
    {
        var r = await Run(input.Split(' '));
        Assert.AreNotEqual(0, r.Exit);
        Assert.IsFalse(string.IsNullOrWhiteSpace(r.Error));
    }

    [DataTestMethod]
    [DataRow("trace.midx", false)]
    [DataRow("test space 漢字.midx", true)]
    public async Task Inspect(string name, bool heap)
    {
        var path = PathOf(name);
        Store.WriteIndex(path, false, default, db =>
        {
            if (heap)
                db.Add("heaps", new HeapRow(1, "10", true));
            else
                db.Add("traces", new TraceRow("t", DateTime.UnixEpoch, 12, 0, true));
            db.Add("diagnostics", new DiagnosticRow("samples", "absent"));
            db.Add("eventPayloads", new PayloadRow("t", 1, "P", "E", "F", "private-value"));
        });
        var r = await Run("inspect", path);
        Assert.AreEqual(0, r.Exit, r.Error);
        Assert.AreEqual("", r.Error);
        Assert.IsFalse(r.Output.Contains("private-value"));
        using var json = JsonDocument.Parse(r.Output);
        var root = json.RootElement;
        Assert.AreEqual(JsonValueKind.String, root.GetProperty("fingerprint").ValueKind);
        Assert.AreEqual(37, root.GetProperty("counts").EnumerateObject().Count());
        Assert.AreEqual(1, root.GetProperty("counts").GetProperty("eventPayloads").GetInt32());
        Assert.AreEqual(heap ? 1 : 0, root.GetProperty("heaps").GetArrayLength());
        Assert.AreEqual(heap ? 0 : 1, root.GetProperty("traces").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("diagnostics").GetArrayLength());
    }

    [DataTestMethod]
    [DataRow("p")]
    [DataRow("p:e")]
    [DataRow(":e:f")]
    [DataRow("p::f")]
    [DataRow("p:e:")]
    [DataRow("p:e:f:x")]
    public async Task InvalidPayload(string value)
    {
        var target = PathOf("out.midx");
        var r = await Run("index", PathOf("gone.nettrace"), "--output", target, "--payload", value);
        Assert.AreNotEqual(0, r.Exit);
        Assert.AreEqual("", r.Output);
        StringAssert.Contains(r.Error, "--payload");
        Assert.IsFalse(File.Exists(target));
    }

    [DataTestMethod]
    [DataRow("missing")]
    [DataRow("unsupported")]
    [DataRow("refuse")]
    [DataRow("overwrite")]
    public async Task IndexFailure(string kind)
    {
        var input = PathOf("input.gcdump");
        var output = PathOf("output.midx");
        File.WriteAllText(input, "summary");
        if (kind is "refuse" or "overwrite")
            File.WriteAllText(output, "original");
        var r = kind switch
        {
            "missing" => await Run("index", input),
            "overwrite" => await Run("index", input, "--output", output, "--overwrite"),
            _ => await Run("index", input, "--output", output),
        };
        Assert.AreNotEqual(0, r.Exit);
        Assert.AreEqual("", r.Output);
        if (kind is "refuse" or "overwrite")
            Assert.AreEqual("original", File.ReadAllText(output));
        else
            Assert.IsFalse(File.Exists(output));
    }

    [DataTestMethod]
    [DataRow("gone.midx")]
    [DataRow("broken.midx")]
    public async Task InspectFailure(string name)
    {
        var input = PathOf(name);
        if (name == "broken.midx")
            File.WriteAllText(input, "broken");
        var r = await Run("inspect", input);
        Assert.AreNotEqual(0, r.Exit);
        Assert.AreEqual("", r.Output);
        Assert.IsFalse(string.IsNullOrWhiteSpace(r.Error));
        Assert.IsFalse(r.Error.Contains(input));
    }

    [TestMethod]
    public async Task CancelledIndexLeavesNoOutput()
    {
        var builder = CommandLineApplication.CreateBuilder("musoq");
        builder.AddModule(new DiagnosticsModule());
        var app = builder.Build();
        var output = PathOf("out.midx");
        var parse = await app.ParseAsync(
            app.Route("dotnet", "index", PathOf("absent.nettrace"), "--output", output)
        );
        var validation = await app.ValidateAsync(parse);
        Assert.IsTrue(validation.IsSuccess);
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () =>
            await app.InvokeAsync(
                validation.Invocation!,
                new CommandLineInvocationContext(
                    StandardOutput: TextWriter.Null,
                    StandardError: TextWriter.Null
                ),
                new CancellationToken(true)
            )
        );
        Assert.IsFalse(File.Exists(output));
    }

    [TestMethod]
    public async Task PayloadCoverageSeparatesAliasesMissingAndOmittedFields()
    {
        var root = Environment.GetEnvironmentVariable("MUSOQ_TEST_CAPTURE");
        if (root == null)
            Assert.Inconclusive("Requires controlled Docker capture.");
        var input = Path.Combine(root, "test.nettrace");
        var output = PathOf("coverage.midx");
        const string tpl = "System.Threading.Tasks.TplEventSource:";
        var result = await Run("index", input, "--output", output,
            "--payload", tpl + "TaskWaitBegin/Transfer:Behavior",
            "--payload", tpl + "TaskWait/Send:Behavior",
            "--payload", "Absent:Operation/Start:iteration",
            "--payload", tpl + "TaskWait/Send:Behavior");
        Assert.AreEqual(0, result.Exit, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        var items = json.RootElement.GetProperty("payloads");
        Assert.AreEqual(3, items.GetArrayLength());
        Assert.AreEqual("TaskWait/Send", items[0].GetProperty("IndexedEvent").GetString());
        Assert.AreEqual(0, items[0].GetProperty("MatchedRows").GetInt32());
        Assert.IsNotNull(items[0].GetProperty("Warning").GetString());
        var count = items[1].GetProperty("MatchedRows").GetInt64();
        Assert.IsTrue(count > 0);
        Assert.AreEqual(0, items[2].GetProperty("MatchedRows").GetInt32());
        using var db = Store.Read(output, default);
        Assert.AreEqual(count, db.Counts()["eventPayloads"]);
        Assert.IsFalse(db.Coverage!.Any(c => c.Field == "iteration" && c.Provider == "Diagnostics-Workload"));
        var inspect = await Run("inspect", output);
        using var receipt = JsonDocument.Parse(inspect.Output);
        Assert.AreEqual(items.GetRawText(), receipt.RootElement.GetProperty("payloads").GetRawText());
    }

    [TestMethod]
    public async Task ProfileRetainsSelectedExecutionMarkers()
    {
        var folder = Environment.GetEnvironmentVariable("MUSOQ_TEST_CAPTURE");
        if (folder == null)
            Assert.Inconclusive("Requires controlled Docker capture.");
        var file = PathOf("profile.midx");
        var result = await Run("index", Path.Combine(folder, "test.nettrace"), "--output", file,
            "--preset", "profile", "--payload", "Diagnostics-Workload:Request/Stop:executionId",
            "--payload", "Diagnostics-Workload:Request/Stop:status");
        Assert.AreEqual(0, result.Exit, result.Error);
        using var receipt = JsonDocument.Parse((await Run("inspect", file)).Output);
        var root = receipt.RootElement;
        Assert.AreEqual("profile", root.GetProperty("preset").GetString());
        Assert.IsTrue(root.GetProperty("markerEventsOnly").GetBoolean());
        Assert.AreEqual(2, root.GetProperty("counts").GetProperty("events").GetInt32());
        Assert.AreEqual(4, root.GetProperty("counts").GetProperty("eventPayloads").GetInt32());
        Assert.IsFalse(root.GetProperty("counts").TryGetProperty("jit", out _));
    }

    [TestMethod]
    public async Task RealIndex()
    {
        var path = Environment.GetEnvironmentVariable("MUSOQ_TEST_CAPTURE");
        if (path == null)
            Assert.Inconclusive("Requires controlled Docker capture.");
        var output = PathOf("trace index.midx");
        var input = Path.Combine(path, "test.nettrace");
        foreach (bool replace in new[] { false, true })
        {
            string[] args =
            [
                "index",
                input,
                "--output",
                output,
                "--payload",
                "Diagnostics-Workload:Operation/Start:iteration",
            ];
            var r = await Run(replace ? [.. args, "--overwrite"] : args);
            Assert.AreEqual(0, r.Exit, r.Error);
            Assert.AreEqual("", r.Error);
            using var json = JsonDocument.Parse(r.Output);
            Assert.AreEqual(output, json.RootElement.GetProperty("output").GetString());
            Assert.AreEqual(Store.Version, json.RootElement.GetProperty("version").GetInt32());
            using var db = Store.Read(output, default);
            Assert.AreEqual(
                "0",
                db.Rows<PayloadRow>(Relation.Find("eventPayloads")).First().FieldValue
            );
        }
    }
}
