using System.Globalization;
using System.Runtime.InteropServices;

namespace ParallaxPlayer;

// Only visible files are queued, and property handlers run off the XR thread.
internal sealed class LibraryDurations
{
    static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
    readonly record struct Key(string Path, DateTime ModifiedUtc, long? Size);
    readonly Dictionary<Key, string> cache = [];
    readonly Dictionary<Key, Task<string>> pending = [];
    readonly Queue<Key> completed = [];

    public string Find(LibraryEntry entry)
    {
        if (entry.IsDirectory) return "—";
        var key = new Key(entry.Path, entry.ModifiedUtc, entry.SizeBytes);
        if (cache.TryGetValue(key, out var label)) return label;
        if (pending.Count != 0)
        {
            foreach (var pair in pending.ToArray())
            {
                if (!pair.Value.IsCompleted) continue;
                pending.Remove(pair.Key);
                if (completed.Count >= 256) cache.Remove(completed.Dequeue());
                cache[pair.Key] = pair.Value.GetAwaiter().GetResult();
                completed.Enqueue(pair.Key);
            }
            if (cache.TryGetValue(key, out label)) return label;
        }
        if (pending.Count < 2 && !pending.ContainsKey(key))
            pending[key] = Task.Run(() => FormatDuration(entry.ReadDuration()));
        return "…";
    }

    internal static string FormatSize(long? bytes)
    {
        if (bytes is not { } size) return "—";
        double value = size;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    static string FormatDuration(TimeSpan? duration) => duration is not { } time ? "—" :
        time.TotalHours >= 1 ? $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";

    internal static TimeSpan? Read(string path)
    {
#if ANDROID
        return AndroidArtwork.Duration(path);
#else
        Guid iid = typeof(IPropertyStore).GUID;
        IPropertyStore? store = null;
        PropVariant value = default;
        try
        {
            if (SHGetPropertyStoreFromParsingName(path, 0, 0, in iid, out store) < 0 || store is null ||
                store.GetValue(in DurationKey, out value) < 0 || value.Type != 21 || value.UInt64 == 0 ||
                value.UInt64 > long.MaxValue) return null;
            return TimeSpan.FromTicks((long)value.UInt64);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        { return null; }
        finally
        {
            PropVariantClear(ref value);
            if (store is not null) Marshal.ReleaseComObject(store);
        }
#endif
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    readonly struct PropertyKey(Guid format, uint id)
    {
        public readonly Guid Format = format;
        public readonly uint Id = id;
    }

    static readonly PropertyKey DurationKey = new(new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), 3);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public ulong UInt64;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHGetPropertyStoreFromParsingName(string path, nint context, uint flags,
        in Guid iid, out IPropertyStore? store);

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
}
