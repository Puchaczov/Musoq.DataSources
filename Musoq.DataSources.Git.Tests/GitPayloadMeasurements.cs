using System.Diagnostics;
using Musoq.DataSources.Git.Tests.Components;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.Git.Tests;

[TestClass]
[DoNotParallelize]
public sealed class GitPayloadMeasurements
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompiledAccess(bool cli)
    {
        var linked = "";
        using var fixture = cli ? ModernWorktreeTests.Create(out linked) : OfflineGitFixture.Create();
        var path = cli ? linked : fixture.SeedPath;
        File.WriteAllText(Path.Combine(path, "old.txt"), "rename\n");
        File.WriteAllText(Path.Combine(path, "unchanged.dat"), new string('x', 1024 * 1024));
        File.WriteAllBytes(Path.Combine(path, "blob.bin"), [0, 1, 2]);
        OfflineGitFixture.RunGit(path, "add", "--", "old.txt", "unchanged.dat", "blob.bin");
        OfflineGitFixture.RunGit(path, "commit", "-qm", "before");
        OfflineGitFixture.RunGit(path, "mv", "old.txt", "new.txt");
        File.WriteAllBytes(Path.Combine(path, "blob.bin"), [0, 7, 9]);
        File.WriteAllBytes(Path.Combine(path, "added.txt"), [0xef, 0xbb, 0xbf, 0x61, 0xff, 0x0a]);
        OfflineGitFixture.RunGit(path, "add", "--", "added.txt", "blob.bin");
        OfflineGitFixture.RunGit(path, "commit", "-qm", "after");

        var repo = $" from git.repository('{path.Escape()}') r cross apply r.";
        const string revisions = "(r.CommitFrom('HEAD~1'), r.CommitFrom('HEAD'))";
        var patch = repo + "PatchBetween" + revisions + " p";
        var entries = patch + " cross apply p.Changes c";
        var text = repo + "DifferenceBetween" + revisions + " d where d.Path = 'added.txt'";
        foreach (var (key, sql) in new[]
                 {
                     ("paths", "select c.Path" + entries),
                     ("take", "select c.Path" + entries + " take 1"),
                     ("filtered", "select c.Path" + entries + " where c.Path = 'added.txt'"),
                     ("stats", "select p.LinesAdded, p.LinesDeleted" + patch),
                     ("patch", "select p.Content" + patch),
                     ("text", "select d.NewContent" + text),
                     ("text-bytes", "select d.NewContent, d.ToHex(d.NewContentBytes, '|')" + text),
                     ("bytes-text", "select d.ToHex(d.NewContentBytes, '|'), d.NewContent" + text)
                 })
        {
            var name = $"git-{cli}-{key}";
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new GitSchemaProvider());
            using (GitCliProcessMetrics.BeginMeasurement())
            {
                var values = query.Run().ToArray();
                Console.WriteLine($"process,{name},{GitCliProcessMetrics.Snapshot().StartedProcesses}");
                if (key == "paths")
                {
                    var paths = values.Select(r => r.GetValue<string>(0)).ToArray();
                    Assert.IsTrue(paths.Contains("added.txt") && paths.Contains("blob.bin") && paths.Contains("new.txt"));
                    Assert.IsFalse(paths.Contains("unchanged.dat"));
                }
                else
                {
                    Assert.AreEqual(1, values.Length);
                    var row = values.Single();
                    if (key == "filtered") Assert.AreEqual("added.txt", row.GetValue<string>(0));
                    if (key == "patch") StringAssert.Contains(row.GetValue<string>(0), "added.txt");
                    if (key == "stats") Assert.IsTrue(row.GetValue<int>(0) > 0);
                    if (key.Contains("text"))
                        Assert.AreEqual("a\uFFFD\n", row.GetValue<string>(key == "bytes-text" ? 1 : 0));
                    if (key.Contains("bytes"))
                        Assert.AreEqual("EF|BB|BF|61|FF|0A", row.GetValue<string>(key == "bytes-text" ? 0 : 1));
                }
            }

            var first = new List<long>();
            long Consume()
            {
                var start = Stopwatch.GetTimestamp();
                long sum = 0;
                var seen = false;
                foreach (var row in query.Run())
                {
                    if (!seen) { first.Add(Stopwatch.GetElapsedTime(start).Ticks); seen = true; }
                    sum += key switch
                    {
                        "stats" => row.GetValue<int>(0) + row.GetValue<int>(1),
                        "bytes-text" => row.GetValue<string>(0).Length + row.GetValue<string>(1).Length,
                        "text-bytes" => row.GetValue<string>(0).Length + row.GetValue<string>(1).Length,
                        _ => row.GetValue<string>(0).Length
                    };
                }
                return sum;
            }

            Console.WriteLine($"begin,{name}");
            ProviderMeasurement.Run(name, Consume, Consume());
            if (ProviderMeasurement.Enabled)
                foreach (var ticks in first.TakeLast(10)) Console.WriteLine($"first,{name},{ticks}");
        }
    }
}
