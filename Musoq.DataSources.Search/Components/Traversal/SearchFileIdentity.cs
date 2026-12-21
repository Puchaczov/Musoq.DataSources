#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Musoq.DataSources.Search.Components.Traversal;

internal static class SearchFileIdentity
{
    public static string? TryCapture(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (handle.IsInvalid)
            return null;

        if (OperatingSystem.IsLinux())
        {
            const int atEmptyPath = 0x1000;
            const uint statxIno = 0x100;
            try
            {
                if (Statx(handle, "", atEmptyPath, statxIno, out var file) == 0 && (file.Mask & statxIno) != 0)
                    return $"{file.DeviceMajor:x8}:{file.DeviceMinor:x8}:{file.Inode:x16}";
            }
            catch (EntryPointNotFoundException)
            {
                // Older libc implementations only support the metadata fallback.
            }
            return null;
        }

        if (!OperatingSystem.IsWindows())
            return null;

        if (!GetFileInformationByHandle(handle, out var information))
            return null;

        return string.Create(
            8 + 1 + 16,
            information,
            static (destination, value) =>
            {
                value.VolumeSerialNumber.TryFormat(
                    destination[..8],
                    out _,
                    "x8");
                destination[8] = ':';
                value.FileIndexHigh.TryFormat(
                    destination.Slice(9, 8),
                    out _,
                    "x8");
                value.FileIndexLow.TryFormat(
                    destination.Slice(17, 8),
                    out _,
                    "x8");
            });
    }

    // Linux UAPI struct statx has the same layout on 32- and 64-bit architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(SafeFileHandle fd, string path, int flags, uint mask, out LinuxStatx result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file,
        out ByHandleFileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
