using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CydStats.Plugins;

// Hold source directories open while reading, so names cannot be redirected mid-read.
sealed class PluginSourceDirectories : IDisposable
{
    const uint OpenReparsePoint = 0x00200000;
    const uint BackupSemantics = 0x02000000;
    const uint GenericRead = 0x80000000;
    const uint ReadAttributes = 0x80;
    readonly List<SafeFileHandle> handles = [];

    public PluginSourceDirectories(string path)
    {
        var parents = new Stack<string>();
        for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            parents.Push(dir.FullName);
        try
        {
            foreach (string parent in parents)
                handles.Add(Open(parent, directory: true));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static FileStream OpenFile(string path)
    {
        var handle = Open(path, directory: false);
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    static SafeFileHandle Open(string path, bool directory)
    {
        var handle = CreateFileW(path, directory ? ReadAttributes : GenericRead,
            directory ? FileShare.ReadWrite : FileShare.Read, IntPtr.Zero, FileMode.Open,
            OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        if (!handle.IsInvalid && GetFileType(handle) == 1 && GetFileInformationByHandle(handle, out var info) &&
            (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
            info.Attributes.HasFlag(FileAttributes.Directory) == directory && (directory || info.Links == 1))
            return handle;
        handle.Dispose();
        throw new InvalidDataException("Plugin paths must contain regular files and directories without links.");
    }

    public void Dispose()
    {
        for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    static extern uint GetFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
