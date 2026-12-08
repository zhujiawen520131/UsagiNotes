using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace UsagiNotes.Core;

// Compare physical files as well as path spelling when protecting an open database.
// This handles junctions, drive aliases, short names and hard links.
internal readonly record struct FileIdentity(uint Volume, uint High, uint Low)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint Attributes;
        public FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, LinkCount, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);

    internal static FileIdentity? Read(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(file, out var info))
            throw new IOException("无法核对备份路径指向的文件。", new Win32Exception(Marshal.GetLastWin32Error()));
        return new FileIdentity(info.Volume, info.IndexHigh, info.IndexLow);
    }
}
