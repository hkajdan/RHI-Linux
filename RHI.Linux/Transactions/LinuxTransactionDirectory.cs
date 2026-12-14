using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace RHI.Linux.Transactions;

internal sealed record FileFingerprint(string Sha256, int Mode, int Length);

internal sealed record FileImage(byte[] Bytes, string Sha256, int Mode)
{
    public FileFingerprint Fingerprint => new(Sha256, Mode, Bytes.Length);
    public static FileImage Create(byte[] bytes, int mode) => new(bytes, Hash(bytes), mode);
    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

// Linux x64 UAPI. All game and journal operations use an already-open directory descriptor.
internal sealed class LinuxTransactionDirectory : IDisposable
{
    private const int AtCurrentDirectory = -100, AtEmptyPath = 0x1000, AtFollow = 0x400;
    private const int DirectoryFlag = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000, PathFlag = 0x200000;
    private const int TempFile = 0x400000 | DirectoryFlag, Create = 0x40, Exclusive = 0x80;
    private const int Regular = 0x8000, KindMask = 0xf000, OwnerOnly = 0x180, PrivateDirectory = 0x1c0;
    private const int NotFound = 2, Exists = 17, WouldBlock = 11;
    private const string Libc = "libc";
    private readonly SafeFileHandle handle;

    private LinuxTransactionDirectory(SafeFileHandle handle) => this.handle = handle;

    public static LinuxTransactionDirectory Open(string path, bool create = false, IReadOnlySet<string>? forbidden = null)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("S03 requires Linux x64.");
        SafeFileHandle current = OpenFd(AtCurrentDirectory, "/", DirectoryFlag | NoFollow | CloseOnExec);
        try
        {
            foreach (var component in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                RejectForbidden(current, forbidden);
                int next = openat(Fd(current), component, DirectoryFlag | NoFollow | CloseOnExec, 0);
                if (next < 0 && create && Marshal.GetLastPInvokeError() == NotFound)
                {
                    if (mkdirat(Fd(current), component, PrivateDirectory) < 0 && Marshal.GetLastPInvokeError() != Exists)
                        throw Error("create state directory", component);
                    Sync(current);
                    next = openat(Fd(current), component, DirectoryFlag | NoFollow | CloseOnExec, 0);
                }
                if (next < 0)
                {
                    int errno = Marshal.GetLastPInvokeError();
                    var error = Error("open directory without following links", component, errno);
                    throw errno == NotFound ? new DirectoryNotFoundException(error.Message, error) : error;
                }
                current.Dispose();
                current = new(next, ownsHandle: true);
            }
            RejectForbidden(current, forbidden);
            return new(current);
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    public string Identity => ReadIdentity(handle);

    private static string ReadIdentity(SafeFileHandle fd)
    {
        var info = Stat(fd);
        return FormattableString.Invariant($"{info.DeviceMajor}:{info.DeviceMinor}:{info.Inode}");
    }

    private static void RejectForbidden(SafeFileHandle fd, IReadOnlySet<string>? forbidden)
    {
        if (forbidden?.Contains(ReadIdentity(fd)) == true)
            throw new TransactionRefusedException("The state directory resolves into the installation or prefix.");
    }

    public void RequireFileOwnershipCompatible()
    {
        var info = Stat(handle);
        if ((info.Mode & 0x400) != 0 && info.Gid != getegid())
            throw new TransactionRefusedException("A directory with inherited foreign group ownership is not supported by S03.");
    }

    public void RequirePrivateState()
    {
        var info = Stat(handle);
        if (info.Uid != geteuid() || (info.Mode & 0x3f) != 0)
            throw new TransactionRefusedException("The state directory must be owned by this user and private (0700).");
        RequireFileOwnershipCompatible();
    }

    public SafeFileHandle Lock(string name)
    {
        // Never unlink a lock file: old and new processes must contend on the same inode.
        int fd = openat(Fd(handle), name, CloseOnExec | NoFollow | Create | Exclusive | 2, OwnerOnly);
        if (fd < 0 && Marshal.GetLastPInvokeError() == Exists)
        {
            using var entry = OpenFd(Fd(handle), name, PathFlag | NoFollow | CloseOnExec);
            RequireRegular(Stat(entry), name);
            fd = openat(AtCurrentDirectory, ProcPath(entry), CloseOnExec | 2, 0);
        }
        if (fd < 0)
            throw Error("open lock", name);
        var locked = new SafeFileHandle(fd, ownsHandle: true);
        if (flock(fd, 2 | 4) == 0) // LOCK_EX | LOCK_NB
            return locked;
        int errno = Marshal.GetLastPInvokeError();
        locked.Dispose();
        if (errno == WouldBlock)
            throw new TransactionBusyException("The installation or prefix is locked by another RHI operation.");
        throw Error("lock", name, errno);
    }

    internal IEnumerable<string> Names() =>
        Directory.EnumerateFileSystemEntries(ProcPath(handle)).Select(Path.GetFileName).OfType<string>();

    internal FileStream OpenForInspection(string name)
    {
        using var entry = OpenFd(Fd(handle), name, PathFlag | NoFollow | CloseOnExec);
        if ((Stat(entry).Mode & KindMask) != Regular)
            throw new TransactionRefusedException($"'{name}' is not an ordinary, non-linked executable.");
        var readable = OpenFd(AtCurrentDirectory, ProcPath(entry), CloseOnExec);
        try { return new FileStream(readable, FileAccess.Read); }
        catch { readable.Dispose(); throw; }
    }

    internal FileStream? OpenReadable(string name, int maximumBytes, bool gameTarget, out int mode, out int length)
    {
        mode = length = 0;
        if (gameTarget && Names().Any(actual => !StringComparer.Ordinal.Equals(actual, name)
                && StringComparer.OrdinalIgnoreCase.Equals(actual, name)))
            throw new TransactionRefusedException($"Case-insensitive collision with '{name}'.");

        int fd = openat(Fd(handle), name, PathFlag | NoFollow | CloseOnExec, 0);
        if (fd < 0 && Marshal.GetLastPInvokeError() == NotFound)
            return null;
        if (fd < 0)
            throw Error("inspect file", name);
        using var entry = new SafeFileHandle(fd, ownsHandle: true);
        var info = Stat(entry);
        RequireRegular(info, name);
        if (info.Size > (ulong)maximumBytes)
            throw new TransactionRefusedException($"File '{name}' exceeds the transaction size limit.");
        var readable = OpenFd(AtCurrentDirectory, ProcPath(entry), CloseOnExec);
        try
        {
            if (gameTarget && flistxattr(Fd(readable), IntPtr.Zero, UIntPtr.Zero) != 0)
                throw new TransactionRefusedException($"Extended attributes on '{name}' cannot be backed up.");
            mode = info.Mode & 0x1ff;
            length = (int)info.Size;
            return new FileStream(readable, FileAccess.Read);
        }
        catch { readable.Dispose(); throw; }
    }

    public FileImage? Read(string name, int maximumBytes, bool gameTarget = false)
    {
        using var stream = OpenReadable(name, maximumBytes, gameTarget, out int mode, out int length);
        if (stream is null)
            return null;
        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new TransactionRefusedException($"File '{name}' changed while being read.");
        return FileImage.Create(bytes, mode);
    }

    internal FileFingerprint? Fingerprint(string name, int maximumBytes, bool gameTarget = false)
    {
        using var stream = OpenReadable(name, maximumBytes, gameTarget, out int mode, out int length);
        return stream is null ? null : new(Transfer(stream, Stream.Null, length, name), mode, length);
    }

    public void Set(string name, FileImage? before, FileImage after, string stage, int maximumBytes,
        Action? afterStaging = null) =>
        Set(name, before?.Fingerprint, after.Fingerprint, () => new MemoryStream(after.Bytes, writable: false),
            stage, maximumBytes, afterStaging: afterStaging);

    internal void Set(string name, FileFingerprint? before, FileFingerprint? after, Func<Stream>? source,
        string stage, int maximumBytes, bool gameTarget = false, Action? midCopy = null, Action? afterStaging = null)
    {
        void VerifyBefore()
        {
            if (before != Fingerprint(name, maximumBytes, gameTarget))
                throw new TransactionRefusedException($"File '{name}' was modified outside the transaction.");
        }

        VerifyBefore();
        if (after is null)
        {
            if (unlinkat(Fd(handle), name, 0) < 0)
                throw Error("remove file", name);
        }
        else if (Fingerprint(stage, maximumBytes) is { } staged)
        {
            // Recovery after a crash between linking a complete inode and renaming it.
            if (before is null || staged != after)
                throw new TransactionRefusedException($"Unrecognized staging file '{stage}'.");
            VerifyBefore();
            Replace(stage, name);
        }
        else
        {
            // The inode is invisible during copy; a killed process cannot leave a partial target.
            using var temporary = OpenFd(Fd(handle), ".", TempFile | CloseOnExec | 2, OwnerOnly);
            using var stream = new FileStream(temporary, FileAccess.Write);
            using var input = source!();
            if (Transfer(input, stream, after.Length, name, midCopy) != after.Sha256)
                throw new TransactionRefusedException($"Source image for '{name}' does not match the journal.");
            if (fchmod(Fd(temporary), (uint)after.Mode) < 0)
                throw Error("set file mode", name);
            stream.Flush(flushToDisk: true);
            RequireRegular(Stat(temporary) with { Links = 1 }, name); // O_TMPFILE has no link until publication.
            if (gameTarget && flistxattr(Fd(temporary), IntPtr.Zero, UIntPtr.Zero) != 0)
                throw new TransactionRefusedException($"Extended attributes on the temporary image for '{name}' are not supported.");
            VerifyBefore();
            if (linkat(AtCurrentDirectory, ProcPath(temporary), Fd(handle), before is null ? name : stage, AtFollow) < 0)
                throw Error("link complete file without overwriting", name);
            if (before is not null)
            {
                afterStaging?.Invoke();
                VerifyBefore();
                if (Fingerprint(stage, maximumBytes) != after)
                    throw new TransactionRefusedException($"Staging file '{stage}' was modified outside the transaction.");
                Replace(stage, name);
            }
        }
        SyncChanges();
    }

    private static string Transfer(Stream input, Stream output, int length, string name, Action? midpoint = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            Copy(length / 2);
            midpoint?.Invoke();
            Copy(length - length / 2);
            if (input.ReadByte() != -1)
                throw new TransactionRefusedException($"File '{name}' grew during the transfer.");
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }

        void Copy(int remaining)
        {
            while (remaining > 0)
            {
                int count = Math.Min(remaining, buffer.Length);
                int read = input.Read(buffer, 0, count);
                if (read == 0)
                    throw new TransactionRefusedException($"File '{name}' was truncated during the transfer.");
                hash.AppendData(buffer.AsSpan(0, read));
                output.Write(buffer, 0, read);
                remaining -= read;
            }
        }
    }

    internal string? ReadLinkIfPresent(string name)
    {
        byte[] destination = new byte[4096];
        nint count = readlinkat(Fd(handle), name, destination, (nuint)destination.Length);
        if (count < 0 && Marshal.GetLastPInvokeError() == 22) // EINVAL: ordinary non-link entry
            return null;
        if (count < 0)
            throw Error("read preserved link", name);
        if (count == destination.Length)
            throw new TransactionRefusedException($"The preserved link '{name}' is too long.");
        return new System.Text.UTF8Encoding(false, true).GetString(destination, 0, (int)count);
    }

    internal void RequireDefaultWineZDrive()
    {
        using var drives = OpenFd(Fd(handle), "dosdevices", DirectoryFlag | NoFollow | CloseOnExec);
        byte[] destination = new byte[2];
        if (readlinkat(Fd(drives), "z:", destination, (nuint)destination.Length) != 1 || destination[0] != (byte)'/')
            throw new TransactionRefusedException("The selected Proton prefix does not map Z: to /.");
    }

    public void SyncChanges() => Sync(handle);

    private void Replace(string stage, string name)
    {
        if (renameat(Fd(handle), stage, Fd(handle), name) < 0)
            throw Error("replace file", name);
    }

    private static void RequireRegular(Statx info, string name)
    {
        if ((info.Mode & KindMask) != Regular || info.Links != 1 || (info.Mode & 0xe00) != 0
            || info.Uid != geteuid() || info.Gid != getegid())
            throw new TransactionRefusedException($"'{name}' must be an ordinary file with one hard link owned by the current user/group.");
    }

    private static void Sync(SafeFileHandle fd)
    {
        if (fsync(Fd(fd)) < 0)
            throw Error("sync directory", ProcPath(fd));
    }

    private static Statx Stat(SafeFileHandle fd)
    {
        if (statx(Fd(fd), "", AtEmptyPath, 0x7ff, out var info) < 0)
            throw Error("inspect open file", ProcPath(fd));
        if ((info.Mask & 0x37f) != 0x37f)
            throw new TransactionRefusedException("The filesystem does not report the required file metadata.");
        return info;
    }

    private static SafeFileHandle OpenFd(int parent, string path, int flags, uint mode = 0)
    {
        int fd = openat(parent, path, flags, mode);
        if (fd < 0)
            throw Error("open file", path);
        return new(fd, ownsHandle: true);
    }

    private static int Fd(SafeFileHandle fd) => fd.DangerousGetHandle().ToInt32();
    private static string ProcPath(SafeFileHandle fd) => FormattableString.Invariant($"/proc/self/fd/{Fd(fd)}");
    private static IOException Error(string action, string path, int? errno = null) =>
        new($"Cannot {action} '{path}': {new Win32Exception(errno ?? Marshal.GetLastPInvokeError()).Message}");
    public void Dispose() => handle.Dispose();

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(24)] public uint Gid;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport(Libc, SetLastError = true)] private static extern int openat(int fd, string path, int flags, uint mode);
    [DllImport(Libc, SetLastError = true)] private static extern int mkdirat(int fd, string name, uint mode);
    [DllImport(Libc, SetLastError = true)] private static extern int statx(int fd, string path, int flags, uint mask, out Statx stat);
    [DllImport(Libc, SetLastError = true)] private static extern int flock(int fd, int operation);
    [DllImport(Libc, SetLastError = true)] private static extern int fchmod(int fd, uint mode);
    [DllImport(Libc, SetLastError = true)] private static extern long flistxattr(int fd, IntPtr list, UIntPtr size);
    [DllImport(Libc, SetLastError = true)] private static extern int fsync(int fd);
    [DllImport(Libc, SetLastError = true)] private static extern nint readlinkat(int fd, string name, [Out] byte[] buffer, nuint size);
    [DllImport(Libc, SetLastError = true)] private static extern int unlinkat(int fd, string name, int flags);
    [DllImport(Libc, SetLastError = true)] private static extern int linkat(int oldDir, string oldPath, int newDir, string newPath, int flags);
    [DllImport(Libc, SetLastError = true)] private static extern int renameat(int oldDir, string oldPath, int newDir, string newPath);
    [DllImport(Libc)] private static extern uint geteuid();
    [DllImport(Libc)] private static extern uint getegid();
}
