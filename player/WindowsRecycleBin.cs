using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace ParallaxPlayer;

internal static class WindowsRecycleBin
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static bool Within(string path, string folder) => Paths.Equals(path, folder)
        || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static (string Path, bool IsDirectory) Validate(string path, string profile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows Recycle Bin is unavailable.");
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path[3..].Split('\\').Any(part => part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':')))
            throw new IOException("Only ordinary paths on a local Windows drive can be recycled.");

        var root = Path.GetPathRoot(path)!;
        var device = new StringBuilder(1024);
        if (new DriveInfo(root).DriveType != DriveType.Fixed
            || QueryDosDevice(root[..2], device, device.Capacity) == 0
            || !device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase))
            throw new IOException("This drive does not support recycling from the media library.");

        string node = root;
        foreach (string segment in path[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            node = Path.Combine(node, segment);
            if ((File.GetAttributes(node) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Paths through links, mount points or other reparse points cannot be recycled.");
        }

        var longPath = new StringBuilder(32768);
        uint length = GetLongPathName(path, longPath, (uint)longPath.Capacity);
        if (length == 0 || length >= longPath.Capacity) throw new IOException("The item's Windows path could not be resolved.");
        path = Path.TrimEndingDirectorySeparator(longPath.ToString());
        var protectedRoots = new[] {
            AppContext.BaseDirectory, profile, Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(root, "$Recycle.Bin"), Path.Combine(root, "System Volume Information")
        };
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (protectedRoots.Where(value => value.Length != 0).Select(Path.TrimEndingDirectorySeparator)
                .Any(folder => Within(path, folder) || Within(folder, path))
            || (userProfile.Length != 0 && Within(userProfile, path))
            || KnownRoots().Where(folder => !string.IsNullOrEmpty(folder))
                 .Any(folder => Within(Path.TrimEndingDirectorySeparator(folder!), path)))
            throw new IOException("This location contains protected Windows, player, or profile data.");
        return (path, (File.GetAttributes(path) & FileAttributes.Directory) != 0);
    }

    static IEnumerable<string?> KnownRoots()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
            yield return Environment.GetFolderPath(folder);
        Guid downloads = new("374de290-123f-4565-9164-39c4925e467b");
        if (SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out var address) >= 0)
        {
            try { yield return Marshal.PtrToStringUni(address); }
            finally { Marshal.FreeCoTaskMem(address); }
        }
        foreach (string variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            yield return Environment.GetEnvironmentVariable(variable);
    }

    [SupportedOSPlatform("windows")]
    static string GetVolumeId(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var volume = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity))
            throw new IOException("The Windows Recycle Bin volume could not be resolved.");
        int guidStart = volume.ToString().IndexOf('{');
        if (guidStart < 0) throw new IOException("The Windows Recycle Bin volume has no identifier.");
        return volume.ToString()[guidStart..].TrimEnd('\\');
    }

    [SupportedOSPlatform("windows")]
    static object? ReadRegistry(bool machine, string keyPath, string name)
    {
        using var key = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(keyPath);
        return key?.GetValue(name);
    }

    internal static void CheckPolicy(string path, string volumeId, Func<bool, string, string, object?> readRegistry,
        CancellationToken cancellationToken = default)
    {
        const string policyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        const string bitBucket = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
        string volumeKey = bitBucket + @"\Volume\" + volumeId;
        if (Enabled(false, policyPath, "NoRecycleFiles") || Enabled(true, policyPath, "NoRecycleFiles")
            || Enabled(false, bitBucket, "NukeOnDelete") || Enabled(false, volumeKey, "NukeOnDelete"))
            throw new IOException("Windows policy disables the Recycle Bin for this item.");
        if (readRegistry(false, volumeKey, "MaxCapacity") is int mb && mb >= 0)
        {
            if (mb == 0) throw new IOException("Windows policy disables the Recycle Bin for this item.");
            ulong limit = (ulong)mb * 1024 * 1024;
            if (SizeUpToLimit(path, limit, cancellationToken) > limit)
                throw new IOException("The item is larger than the configured Recycle Bin limit.");
        }

        bool Enabled(bool machine, string keyPath, string name) =>
            readRegistry(machine, keyPath, name) is int value && value != 0;
    }

    static ulong SizeUpToLimit(string path, ulong limit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((File.GetAttributes(path) & FileAttributes.Directory) == 0)
            return (ulong)new FileInfo(path).Length;

        ulong size = 0;
        var options = new EnumerationOptions {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        };
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is not FileInfo file) continue;
            size += (ulong)file.Length;
            if (size > limit) break;
        }
        return size;
    }

    [SupportedOSPlatform("windows")]
    internal static string Move(string path, CancellationToken cancellationToken)
    {
        const uint FOF_SILENT = 0x0004, FOF_NOERRORUI = 0x0400, FOF_NO_CONNECTED_ELEMENTS = 0x2000;
        const uint FOFX_RECYCLEONDELETE = 0x00080000, FOFX_EARLYFAILURE = 0x00100000, FOFX_NOCOPYHOOKS = 0x00800000;
        cancellationToken.ThrowIfCancellationRequested();
        CheckPolicy(path, GetVolumeId(path), ReadRegistry, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        IShellItem? source = null;
        object? instance = null;
        try
        {
            Guid itemId = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out source);
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            var operation = (IFileOperation)instance;
            var sink = new RecycleProgress(cancellationToken);
            operation.SetOperationFlags(FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE | FOFX_NOCOPYHOOKS |
                FOF_SILENT | FOF_NO_CONNECTED_ELEMENTS | FOF_NOERRORUI);
            operation.DeleteItem(source, sink);
            try { operation.PerformOperations(); }
            catch (COMException) when (sink.Blocked || sink.Cancelled) { }
            if (sink.Blocked) throw new IOException("The Shell did not offer a recycle-only operation.");
            if (sink.Cancelled) throw new OperationCanceledException(cancellationToken);
            if (operation.GetAnyOperationsAborted()) throw new COMException("Windows cancelled the operation.", unchecked((int)0x800704C7));
            if (sink.DeleteResult < 0) Marshal.ThrowExceptionForHR(sink.DeleteResult);
            if (sink.RecycledPath is null || !Within(sink.RecycledPath, Path.Combine(Path.GetPathRoot(path)!, "$Recycle.Bin"))
                || File.Exists(path) || Directory.Exists(path))
                throw new IOException("Windows did not move the item to the Recycle Bin.");
            return sink.RecycledPath;
        }
        finally
        {
            foreach (var com in new object?[] { instance, source })
                if (com is not null) Marshal.ReleaseComObject(com);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint QueryDosDevice(string drive, StringBuilder target, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetLongPathName(string path, StringBuilder target, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder volume, int count);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        void GetParent(out IShellItem parent);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint sigdn);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IFileOperationProgressSink sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void UnusedSetProgressMessage();
        void UnusedSetProgressDialog();
        void UnusedSetProperties();
        void UnusedSetOwnerWindow();
        void UnusedApplyPropertiesToItem();
        void UnusedApplyPropertiesToItems();
        void UnusedRenameItem();
        void UnusedRenameItems();
        void UnusedMoveItem();
        void UnusedMoveItems();
        void UnusedCopyItem();
        void UnusedCopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void UnusedDeleteItems();
        void UnusedNewItem();
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    [ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr name);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int result, IShellItem? deletedItem);
        [PreserveSig] int PreNewItem(uint flags, IntPtr folder, IntPtr name);
        [PreserveSig] int PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr templateName, uint attributes, int result, IntPtr created);
        [PreserveSig] int UpdateProgress(uint total, uint completed);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class RecycleProgress(CancellationToken cancellationToken) : IFileOperationProgressSink
    {
        public bool Blocked { get; private set; }
        public bool Cancelled { get; private set; }
        public int DeleteResult { get; private set; }
        public string? RecycledPath { get; private set; }
        public int PreDeleteItem(uint flags, IntPtr item)
        {
            const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x80;
            const int E_ABORT = unchecked((int)0x80004004);
            if (cancellationToken.IsCancellationRequested)
            {
                Cancelled = true;
                return E_ABORT;
            }
            if ((flags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0) return 0;
            Blocked = true;
            return E_ABORT;
        }
        public int PostDeleteItem(uint flags, IntPtr item, int result, IShellItem? deletedItem)
        {
            DeleteResult = result;
            if (result >= 0 && deletedItem is not null)
            {
                try { RecycledPath = deletedItem.GetDisplayName(0x80058000); } // SIGDN_FILESYSPATH
                catch (COMException) { }
            }
            return 0;
        }
        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IntPtr item, IntPtr name) => 0;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created) => 0;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name) => 0;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created) => 0;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name) => 0;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created) => 0;
        public int PreNewItem(uint flags, IntPtr folder, IntPtr name) => 0;
        public int PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr templateName, uint attributes, int result, IntPtr created) => 0;
        public int UpdateProgress(uint total, uint completed) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
