using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal static class HeapReader
{
    private static string FindDac(string name, Version version)
    {
        // Only consider runtimes installed on the reader's machine. Never load a path from the dump.
        var current = RuntimeEnvironment.GetRuntimeDirectory();
        if (!OperatingSystem.IsWindows())
            return Path.Combine(current, name);
        var shared = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "dotnet",
            "shared",
            "Microsoft.NETCore.App"
        );
        var candidates = Directory.Exists(shared) ? Directory.EnumerateDirectories(shared) : [];
        foreach (var directory in candidates.Prepend(current))
        {
            var file = Path.Combine(directory, name);
            if (!File.Exists(file))
                continue;
            var v = FileVersionInfo.GetVersionInfo(file);
            if (
                new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart)
                == version
            )
                return file;
        }
        throw new InvalidDataException(
            $"No local DAC matches {version}. Install the matching runtime and architecture."
        );
    }

    private static ClrRuntime OpenRuntime(ClrInfo info, string dac)
    {
        var path = FindDac(dac, info.Version);
        if (!OperatingSystem.IsLinux())
            return info.CreateRuntime(path);

        // Linux heap dumps can omit version resources. Match the ELF build ID
        // of the runtime installed alongside the local DAC instead.
        using var file = File.OpenRead(
            Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "libcoreclr.so")
        );
        if (!MatchesBuildId(file, info.BuildId.AsSpan()))
            throw new InvalidDataException("Install the matching Linux runtime and DAC.");
        return info.CreateRuntime(path, ignoreMismatch: true);
    }

    // Only read the installed runtime, never an ELF file supplied with a capture.
    internal static bool MatchesBuildId(Stream file, ReadOnlySpan<byte> expected)
    {
        if (expected.IsEmpty)
            return false;
        using var reader = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(6).AsSpan().SequenceEqual("\u007fELF\u0002\u0001"u8))
            return false;
        file.Position = 32;
        var headers = reader.ReadInt64();
        file.Position = 54;
        var stride = reader.ReadUInt16();
        var count = reader.ReadUInt16();
        for (int i = 0; i < count; i++)
        {
            file.Position = headers + i * stride;
            if (reader.ReadUInt32() != 4) // PT_NOTE
                continue;
            file.Position += 4;
            var offset = reader.ReadInt64();
            file.Position += 16;
            var end = checked(offset + reader.ReadInt64());
            file.Position = offset;
            while (file.Position + 12 <= end)
            {
                long name = reader.ReadUInt32();
                long size = reader.ReadUInt32();
                var type = reader.ReadUInt32();
                var next = file.Position + ((name + 3) & ~3L) + ((size + 3) & ~3L);
                if (next > end)
                    return false;
                if (type == 3 && name == 4 && reader.ReadUInt32() == 0x00554e47)
                    return size == expected.Length
                        && reader.ReadBytes(expected.Length).AsSpan().SequenceEqual(expected);
                file.Position = next;
            }
        }
        return false;
    }

    internal static void Decode(string path, Store store)
    {
        using var dump = DataTarget.LoadDump(path, new DataTargetOptions { SymbolPaths = [] });
        if (dump.ClrVersions.Length == 0)
            throw new InvalidDataException("No managed runtime found. Capture a heap dump.");
        if (dump.DataReader.Architecture != RuntimeInformation.ProcessArchitecture)
            throw new InvalidDataException(
                "Open the dump with a host matching the process architecture."
            );
        var dac =
            OperatingSystem.IsWindows() ? "mscordaccore.dll"
            : OperatingSystem.IsMacOS() ? "libmscordaccore.dylib"
            : "libmscordaccore.so";
        var id = 0;
        foreach (var info in dump.ClrVersions)
        {
            using var runtime = OpenRuntime(info, dac);
            var heap = runtime.Heap;
            store.Add("heaps", new HeapRow(++id, info.Version.ToString(), heap.CanWalkHeap));
            if (!heap.CanWalkHeap)
            {
                store.Add(
                    "diagnostics",
                    new DiagnosticRow(
                        "objects",
                        "The managed heap cannot be walked. Supply a complete heap dump."
                    )
                );
                continue;
            }
            if (store.Target == "heaps")
                continue;
            bool graph = store.Target is null or "dominators" or "retentionPath";
            long invalid = 0;
            if (store.Target is not ("roots" or "handles"))
                foreach (var segment in heap.Segments)
                {
                    store.Add(
                        "segments",
                        new SegmentRow(
                            id,
                            (long)segment.Start,
                            (long)segment.End,
                            segment.Kind.ToString()
                        )
                    );
                    if (store.Target == "segments")
                        continue;
                    foreach (var obj in segment.EnumerateObjects())
                    {
                        store.Token.ThrowIfCancellationRequested();
                        if (!obj.IsValid)
                        {
                            invalid++;
                            continue;
                        }
                        if (obj.IsFree)
                            continue;
                        store.Add(
                            "objects",
                            new ObjectRow(
                                id,
                                (long)obj.Address,
                                obj.Type?.Name,
                                checked((long)obj.Size),
                                segment.GetGeneration(obj.Address).ToString()
                            )
                        );
                        if (!graph && !store.Wants("references"))
                            continue;
                        foreach (var reference in obj.EnumerateReferencesWithFields(true, true))
                        {
                            if (reference.Object.IsNull)
                                continue;
                            if (!reference.Object.IsValid)
                            {
                                invalid++;
                                continue;
                            }
                            store.Add(
                                "references",
                                new ReferenceRow(
                                    id,
                                    (long)obj.Address,
                                    (long)reference.Object.Address,
                                    reference.IsDependentHandle
                                        ? "dependent handle"
                                        : reference.Field?.Name,
                                    reference.IsDependentHandle
                                )
                            );
                        }
                    }
                }
            if (graph || store.Wants("roots"))
                foreach (var root in heap.EnumerateRoots())
                {
                    if (!root.Object.IsValid)
                    {
                        invalid++;
                        continue;
                    }
                    store.Add(
                        "roots",
                        new RootRow(id, (long)root.Object.Address, root.RootKind.ToString())
                    );
                }
            if (store.Wants("handles"))
                foreach (var handle in runtime.EnumerateHandles())
                    store.Add(
                        "handles",
                        new HandleRow(
                            id,
                            (long)handle.Address,
                            (long)handle.Object.Address,
                            handle.HandleKind.ToString(),
                            handle.IsStrong,
                            handle.HandleKind == ClrHandleKind.Dependent
                                ? (long)handle.Dependent.Address
                                : null
                        )
                    );
            if (invalid != 0)
                store.Add(
                    "diagnostics",
                    new DiagnosticRow(
                        "objects",
                        $"Excluded {invalid} invalid objects, roots or edges. Retention data is incomplete."
                    )
                );
        }
        if (store.Wants("types"))
            Summarize(store);
        if (store.Target is null or "dominators" or "retentionPath")
            Retention.Analyze(store);
    }

    internal static void Summarize(Store store)
    {
        store.Execute(
            "insert into types select RuntimeId,TypeName,count(*),sum(SizeBytes) from objects group by RuntimeId,TypeName"
        );
    }
}
