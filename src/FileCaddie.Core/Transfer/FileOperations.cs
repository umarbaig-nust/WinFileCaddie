using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace FileCaddie.Core.Transfer;

/// <summary>
/// The disk operations the engine is built from. Methods are virtual so tests can inject failures
/// such as a full disk or a second drive.
/// </summary>
public unsafe partial class FileOperations
{
    private const int BufferSize = 1024 * 1024;

    /// <summary>Opens a source so that nobody can write to it while it is copied and verified.</summary>
    public virtual FileStream OpenSource(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);

    /// <summary>
    /// Copies to a file that must not exist yet. CopyFileEx also carries over attributes, dates and
    /// alternate streams, including the "downloaded from the internet" mark.
    /// </summary>
    public virtual void Copy(string source, string destination, Action<long>? onBytes, CancellationToken ct)
    {
        CopyProgressRoutine callback = (_, transferred, _, _, _, _, _, _, _) =>
        {
            onBytes?.Invoke(transferred);
            return ct.IsCancellationRequested ? 1u : 0u; // PROGRESS_CANCEL : PROGRESS_CONTINUE
        };

        const uint failIfExists = 1;
        var ok = CopyFileEx(Extended(source), Extended(destination), Marshal.GetFunctionPointerForDelegate(callback), 0, null, failIfExists);
        var error = Marshal.GetLastPInvokeError();
        GC.KeepAlive(callback);
        if (!ok)
        {
            ct.ThrowIfCancellationRequested();
            throw Errors.Create(error, source);
        }
    }

    /// <summary>Forces a finished copy out of the disk cache, before its original is deleted.</summary>
    public virtual void Flush(string path)
    {
        var attributes = File.GetAttributes(path);
        var isReadOnly = attributes.HasFlag(FileAttributes.ReadOnly);
        if (isReadOnly)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            stream.Flush(flushToDisk: true);
        }

        if (isReadOnly)
        {
            File.SetAttributes(path, attributes);
        }
    }

    public virtual string Hash(Stream stream, Action<long>? onBytes, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = GC.AllocateUninitializedArray<byte>(BufferSize);
        long total = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.AppendData(buffer, 0, read);
            onBytes?.Invoke(total += read);
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    public string HashFile(string path, Action<long>? onBytes, CancellationToken ct)
    {
        using var stream = OpenSource(path);
        return Hash(stream, onBytes, ct);
    }

    /// <summary>
    /// Renames a file in one step. Unlike File.Move this never falls back to an unverified copy when
    /// the destination is on another drive; it fails with <see cref="Errors.NotSameDevice"/>.
    /// </summary>
    public virtual void Rename(string source, string destination, bool replace)
    {
        const uint replaceExisting = 1, writeThrough = 8;
        if (!MoveFileEx(Extended(source), Extended(destination), writeThrough | (replace ? replaceExisting : 0)))
        {
            throw Errors.Create(Marshal.GetLastPInvokeError(), destination);
        }
    }

    /// <summary>Deletes a file, including a read-only one, as Explorer does when it moves files.</summary>
    public virtual void Delete(string path)
    {
        var attributes = File.GetAttributes(path);
        if (!attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.Delete(path);
            return;
        }

        File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        try
        {
            File.Delete(path);
        }
        catch
        {
            File.SetAttributes(path, attributes);
            throw;
        }
    }

    public virtual long? FreeSpace(string folder)
    {
        for (var path = folder; path is not null; path = Path.GetDirectoryName(path))
        {
            if (Directory.Exists(path))
            {
                return GetDiskFreeSpaceEx(Extended(path), out var available, 0, 0) ? (long)Math.Min(available, long.MaxValue) : null;
            }
        }

        return null;
    }

    /// <summary>Whether two paths are on one volume. Only used for estimates; renames find out for themselves.</summary>
    public virtual bool IsSameVolume(string a, string b) =>
        string.Equals(VolumeRoot(a), VolumeRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two paths lead to one file, even through links, short names or network shares.</summary>
    public static bool IsSameFile(string a, string b)
    {
        using var first = OpenForQuery(a);
        using var second = OpenForQuery(b);
        return !first.IsInvalid && !second.IsInvalid && IsSameFile(first, second);
    }

    public static bool IsSameFile(SafeFileHandle a, string b)
    {
        using var second = OpenForQuery(b);
        return !second.IsInvalid && IsSameFile(a, second);
    }

    private static bool IsSameFile(SafeFileHandle a, SafeFileHandle b)
    {
        const int fileIdInfo = 18;
        if (GetFileInformationByHandleEx(a, fileIdInfo, out var idA, (uint)sizeof(FileIdInfo)) &&
            GetFileInformationByHandleEx(b, fileIdInfo, out var idB, (uint)sizeof(FileIdInfo)))
        {
            return idA == idB;
        }

        // Some network and FAT drives only support the older call.
        return GetFileInformationByHandle(a, out var infoA) &&
            GetFileInformationByHandle(b, out var infoB) &&
            infoA.VolumeSerialNumber == infoB.VolumeSerialNumber &&
            infoA.FileIndexHigh == infoB.FileIndexHigh &&
            infoA.FileIndexLow == infoB.FileIndexLow;
    }

    /// <summary>
    /// The real path with links and short names resolved. Parts that do not exist yet are kept as given.
    /// </summary>
    public static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var missing = new Stack<string>();
        for (var current = full; current is not null; current = Path.GetDirectoryName(current))
        {
            using var handle = OpenForQuery(current);
            if (!handle.IsInvalid)
            {
                var resolved = FinalPath(handle) ?? current;
                return missing.Aggregate(resolved, Path.Combine);
            }

            missing.Push(Path.GetFileName(current));
        }

        return full;
    }

    /// <summary>Adds the \\?\ prefix, which lifts the 260 character limit.</summary>
    public static string Extended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        path = Path.GetFullPath(path);
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    private static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[32768];
        fixed (char* p = buffer)
        {
            var length = GetFinalPathNameByHandle(handle, p, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length)
            {
                return null;
            }

            var path = new string(p, 0, (int)length);
            return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
                : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
                : path;
        }
    }

    private static string VolumeRoot(string path)
    {
        var real = RealPath(path);
        var buffer = new char[32768];
        fixed (char* p = buffer)
        {
            return GetVolumePathName(real, p, (uint)buffer.Length) ? new string(p) : Path.GetPathRoot(real) ?? real;
        }
    }

    private static SafeFileHandle OpenForQuery(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        return CreateFile(Extended(path), 0, shareAll, 0, openExisting, backupSemantics, 0);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint CopyProgressRoutine(
        long totalSize, long transferred, long streamSize, long streamTransferred,
        uint streamNumber, uint reason, nint sourceFile, nint destinationFile, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdInfo(ulong Volume, ulong IdLow, ulong IdHigh);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    [LibraryImport("kernel32", EntryPoint = "CopyFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CopyFileEx(string source, string destination, nint progress, nint data, int* cancel, uint flags);

    [LibraryImport("kernel32", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string source, string destination, uint flags);

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdInfo info, uint size);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [LibraryImport("kernel32", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string file, char* volume, uint length);

    [LibraryImport("kernel32", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(string folder, out ulong available, nint total, nint free);
}
