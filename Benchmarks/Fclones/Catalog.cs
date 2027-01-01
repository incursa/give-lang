using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Fclones;

internal sealed class PhysicalFile(string path, long length)
{
    public string Path { get; } = path;
    public long Length { get; } = length;
    public List<string> Names { get; } = [];
}

internal static class Catalog
{
    // lstat (Darwin 64-bit inode ABI) and statx (Linux) avoid following links
    // and give us stable identity, file type and length in a single syscall.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(96)] public long Size;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Size;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static extern int AppleStat(string path, out DarwinStat stat);

    [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static extern int IntelStat(string path, out DarwinStat stat);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dirfd, string path, int flags, uint mask, out LinuxStat stat);

    private readonly record struct Metadata(ulong Device, ulong Inode, int Type, long Size);

    private static Metadata Inspect(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            DarwinStat s;
            int status = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? AppleStat(path, out s) : IntelStat(path, out s);
            if (status == 0) return new(s.Device, s.Inode, s.Mode & 0xf000, s.Size);
        }
        else if (OperatingSystem.IsLinux())
        {
            // AT_FDCWD, AT_SYMLINK_NOFOLLOW, STATX_BASIC_STATS
            if (Statx(-100, path, 0x100, 0x7ff, out var s) == 0)
                return new(((ulong)s.DeviceMajor << 32) | s.DeviceMinor, s.Inode, s.Mode & 0xf000, s.Size);
        }
        else throw new PlatformNotSupportedException("Requires macOS or Linux with statx.");
        throw new IOException($"Cannot inspect {path}", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    public static IReadOnlyCollection<PhysicalFile> Scan(string root)
    {
        if (Inspect(root).Type != 0x4000) throw new IOException("Expected a directory, excluding symlinks.");
        var files = new Dictionary<(ulong, ulong), PhysicalFile>();
        var dirs = new Stack<string>();
        dirs.Push(root);
        while (dirs.TryPop(out var dir))
        foreach (string path in Directory.EnumerateFileSystemEntries(dir))
        {
            if (Path.GetFileName(path.AsSpan())[0] == '.') continue;
            var info = Inspect(path);
            if (info.Type == 0x4000) dirs.Push(path);
            if (info.Type != 0x8000 || info.Size < 1) continue;
            var key = (info.Device, info.Inode);
            if (!files.TryGetValue(key, out var file))
                files.Add(key, file = new(path, info.Size));
            file.Names.Add(Path.GetRelativePath(root, path));
        }
        return files.Values;
    }
}
