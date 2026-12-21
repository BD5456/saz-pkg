// SPDX-License-Identifier: MIT
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SazPkg;

internal static class SafeNames
{
    internal static string Relative(string archiveName)
    {
        if (string.IsNullOrEmpty(archiveName) || archiveName.Length > 32700) throw new InvalidDataException("Empty or excessive output path.");
        string[] parts = archiveName.Replace('\\', '/').Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 || part.Length > 255 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' '))
                throw new InvalidDataException("Unsafe path component (empty, dot, parent, long, or trailing dot/space).");
            if (part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)))
                throw new InvalidDataException("Unsafe filename / absolute path / alternate data stream.");
            string stem = part.Split('.')[0].TrimEnd(' ', '.').ToUpperInvariant();
            bool port = stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && "123456789¹²³".Contains(stem[3]);
            if (port || stem is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" or "CONIN$" or "CONOUT$")
                throw new InvalidDataException("Windows reserved device filename.");
        }
        return string.Join(Path.DirectorySeparatorChar, parts);
    }
    internal static bool Within(string path, string directory)
    {
        string p = Path.GetFullPath(path), d = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return string.Equals(p, d, StringComparison.OrdinalIgnoreCase) || p.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    internal static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    internal static void CheckNotLink(string path)
    {
        if ((Attributes(path).GetValueOrDefault() & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Refusing symbolic link / junction / reparse point: " + path);
    }
    internal static void CheckAncestors(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)))
        {
            CheckNotLink(p);
            if (Path.GetPathRoot(p) == p) break;
        }
    }
}

/// <summary>Output is a local Windows directory. Directory handles prevent ancestor replacement;
/// temporary files stay exclusively open through by-handle, no-replace atomic publication.</summary>
internal sealed class SafeOutput : IDisposable
{
    internal string Root { get; }
    private readonly DirectoryLease rootLease;
    internal SafeOutput(string root)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The hardened writer currently supports Windows only; list/verify are portable.");
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Root.StartsWith("\\\\", StringComparison.Ordinal) || Root == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(Root)!))
            throw new IOException("Choose a subdirectory on a local drive, not a drive root or network share.");
        rootLease = DirectoryLease.FromRoot(Root, create: true);
    }
    internal string Target(string relative)
    {
        string safe = SafeNames.Relative(relative);
        string target = Path.GetFullPath(Path.Combine(Root, safe));
        if (!SafeNames.Within(target, Root) || target.Length > 32700) throw new IOException("Output path escapes root or is too long.");
        return target;
    }
    internal void Preflight(string relative, bool resume)
    {
        string target = Target(relative);
        SafeNames.CheckAncestors(target);
        var a = SafeNames.Attributes(target);
        if (a is not null && ((a.Value & FileAttributes.Directory) != 0 || !resume))
            throw new IOException("Destination already exists; no overwrites are allowed: " + target);
        for (string? p = Path.GetDirectoryName(target); p != Root && p is not null; p = Path.GetDirectoryName(p))
        {
            var attr = SafeNames.Attributes(p);
            if (attr is not null && (attr.Value & FileAttributes.Directory) == 0) throw new IOException("Output parent is a file: " + p);
        }
    }
    internal bool ExistingMatches(string relative, Entry entry, CancellationToken cancellation)
    {
        string target = Target(relative);
        using var lease = DirectoryLease.Below(Root, Path.GetDirectoryName(target)!, create: false);
        if (SafeNames.Attributes(target) is null) return false;
        using SafeFileHandle handle = NativeFiles.OpenReadNoFollow(target);
        using var stream = new FileStream(handle, FileAccess.Read, 64 * 1024);
        if (stream.Length != entry.Size) throw new IOException("Existing file size differs; no overwrite: " + target);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        byte[] block = new byte[64 * 1024];
        int n;
        while ((n = stream.Read(block)) != 0) { cancellation.ThrowIfCancellationRequested(); md5.AppendData(block, 0, n); }
        if (!CryptographicOperations.FixedTimeEquals(md5.GetHashAndReset(), entry.Md5))
            throw new IOException("Existing file MD5 differs; no overwrite: " + target);
        return true;
    }
    internal void WriteAtomic(string relative, Action<Stream> write)
    {
        string target = Target(relative);
        using var lease = DirectoryLease.Below(Root, Path.GetDirectoryName(target)!, create: true);
        if (SafeNames.Attributes(target) is not null) throw new IOException("Destination exists; refusing to overwrite: " + target);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, ".sazpkg-" + Guid.NewGuid().ToString("N") + ".tmp");
        using SafeFileHandle handle = NativeFiles.CreateTemporary(temporary);
        using var output = new FileStream(handle, FileAccess.Write, 64 * 1024);
        bool committed = false;
        try
        {
            write(output);
            output.Flush(flushToDisk: true);
            NativeFiles.RenameNoReplace(handle, target);
            committed = true;
        }
        finally { if (!committed) NativeFiles.DeleteOnClose(handle); }
    }
    public void Dispose() => rootLease.Dispose();
}

internal sealed class DirectoryLease : IDisposable
{
    private readonly List<SafeFileHandle> handles = [];
    private DirectoryLease() { }
    internal static DirectoryLease FromRoot(string target, bool create)
    {
        var lease = new DirectoryLease();
        try
        {
            string root = Path.GetPathRoot(target)!;
            lease.Open(root, false);
            string at = root;
            foreach (string part in Path.GetRelativePath(root, target).Split(Path.DirectorySeparatorChar))
            {
                if (part == ".") continue;
                at = Path.Combine(at, part); lease.Open(at, create);
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
    internal static DirectoryLease Below(string root, string target, bool create)
    {
        var lease = new DirectoryLease();
        try
        {
            string at = root;
            foreach (string part in Path.GetRelativePath(root, target).Split(Path.DirectorySeparatorChar))
            {
                if (part == ".") continue;
                if (part == "..") throw new IOException("Directory escapes output root.");
                at = Path.Combine(at, part);
                if (!create && SafeNames.Attributes(at) is null) return lease;
                lease.Open(at, create);
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
    private void Open(string path, bool create)
    {
        var attributes = SafeNames.Attributes(path);
        if (attributes is null && create) Directory.CreateDirectory(path);
        handles.Add(NativeFiles.OpenDirectory(path));
    }
    public void Dispose()
    {
        for (int i = handles.Count - 1; i >= 0; --i) handles[i].Dispose();
        handles.Clear();
    }
}

internal static class NativeFiles
{
    private const uint ReadAttributes = 0x80, GenericRead = 0x80000000, GenericWrite = 0x40000000, Delete = 0x10000;
    private const uint Reparse = 0x00200000, Backup = 0x02000000, Sequential = 0x08000000;
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, IntPtr info, uint size);

    private static string NativePath(string path) => path.StartsWith("\\\\?\\", StringComparison.Ordinal) ? path : "\\\\?\\" + path;
    private static SafeFileHandle Open(string path, uint access, uint share, uint disposition, uint flags, bool? directory)
    {
        var handle = CreateFileW(NativePath(path), access, share, IntPtr.Zero, disposition, flags, IntPtr.Zero);
        if (handle.IsInvalid) { int code = Marshal.GetLastWin32Error(); handle.Dispose(); throw new IOException("Cannot safely open " + path, new Win32Exception(code)); }
        try
        {
            if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0) throw new IOException("Refusing reparse point: " + path);
            if (directory.HasValue && ((info.Attributes & (uint)FileAttributes.Directory) != 0) != directory.Value)
                throw new IOException("Unexpected file/directory type: " + path);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }
    internal static SafeFileHandle OpenDirectory(string path) => Open(path, ReadAttributes, 1, 3, Backup | Reparse, true);
    internal static SafeFileHandle OpenReadNoFollow(string path) => Open(path, GenericRead, 1, 3, Sequential | Reparse, false);
    internal static SafeFileHandle CreateTemporary(string path) => Open(path, GenericWrite | Delete, 0, 1, Sequential | Reparse | 0x80, false);
    internal static void RenameNoReplace(SafeFileHandle handle, string target)
    {
        // FILE_RENAME_INFO: a BOOLEAN/DWORD union, pointer-aligned HANDLE, DWORD byte length, WCHAR[] name.
        byte[] name = Encoding.Unicode.GetBytes(NativePath(target));
        int rootOffset = IntPtr.Size == 8 ? 8 : 4;
        int lengthOffset = rootOffset + IntPtr.Size, nameOffset = lengthOffset + 4;
        int size = nameOffset + name.Length + 2;
        IntPtr memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, memory, size); // ReplaceIfExists=false, RootDirectory=NULL.
            Marshal.WriteInt32(memory, lengthOffset, name.Length);
            Marshal.Copy(name, 0, IntPtr.Add(memory, nameOffset), name.Length);
            if (!SetFileInformationByHandle(handle, 3, memory, (uint)size))
                throw new IOException("Atomic no-overwrite publication failed: " + target, new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
    internal static void DeleteOnClose(SafeFileHandle handle)
    {
        IntPtr memory = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(memory, 1);
            if (!SetFileInformationByHandle(handle, 4, memory, 4))
                Console.Error.WriteLine("WARNING: could not mark the tool's temporary file for cleanup; inspect .sazpkg-*.tmp in the output directory.");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
}
