using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace ParallaxPlayer;

public enum FolderSortKey { Name, Modified, Size, Duration }
public readonly record struct FolderSort(FolderSortKey Key, bool Descending = false)
{
    public FolderSort Toggle(FolderSortKey column) => new(column, Key != column || !Descending);
    internal static string Label(FolderSortKey column) => column switch {
        FolderSortKey.Name => "파일명", FolderSortKey.Modified => "수정한 날짜",
        FolderSortKey.Size => "용량", FolderSortKey.Duration => "재생 시간",
        _ => throw new ArgumentOutOfRangeException(nameof(column))
    };
    internal string Header(FolderSortKey column) =>
        Key == column ? Label(column) + (Descending ? " ↓" : " ↑") : Label(column);
}
public sealed record LibraryEntry(string Path, string Name, bool IsDirectory, DateTime ModifiedUtc)
{
    readonly Lazy<TimeSpan?> duration = new(() => IsDirectory ? null : LibraryDurations.Read(Path));
    internal TimeSpan? ReadDuration() => duration.Value;
    public long? SizeBytes { get; init; }
    internal DateTime? DirectoryCreatedUtc { get; init; }
}
public sealed record LibrarySnapshot(string Folder, IReadOnlyList<LibraryEntry> Entries, FolderSort Sort,
    IReadOnlyList<string> SelectedPaths, string? FocusedPath, bool Loading, string? Error)
{
    public bool ReadingDurations { get; init; }
}
public enum RecycleStatus { Recycled, CoveredByParent, Failed, Cancelled }
public sealed record RecycleResult(string Path, RecycleStatus Status, string? Error = null)
{
    internal string? RecycledPath { get; init; }
}

public sealed class MediaLibrary : IDisposable
{
    public sealed class RecycleConfirmation
    {
        internal RecycleConfirmation(MediaLibrary owner, long revision, LibraryEntry[] entries)
        {
            Owner = owner;
            Revision = revision;
            Entries = Array.AsReadOnly(entries);
        }

        internal MediaLibrary Owner { get; }
        internal long Revision { get; }
        internal bool Used { get; set; }
        public IReadOnlyList<LibraryEntry> Entries { get; }
        public bool IncludesDirectoryContents => Entries.Any(entry => entry.IsDirectory);
    }

    sealed record FolderPreferences([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] FolderSort Sort, string[] SelectedPaths, string? FocusedPath)
    {
        public bool DetailedView { get; init; } = true;
        public static readonly FolderPreferences Default = new(default, [], null);
    }

    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static string DisplayName(string path)
    {
        string name = Path.GetFileName(path);
#if ANDROID
        return HeadsetSources.DisplayName(path,name);
#else
        return name;
#endif
    }

    static readonly HashSet<string> Extensions = new(Paths)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".flv", ".ogv"
    };
    readonly object gate = new();
    readonly string profile;
    readonly LibraryProfileFile<Dictionary<string, FolderPreferences>> storage;
    readonly Dictionary<string, FolderPreferences> preferences = new(Paths);
    readonly Dictionary<string, Task<LibraryEntry[]>> listings = new(Paths);
    readonly SemaphoreSlim recycleGate = new(1);
    Task pendingWrites = Task.CompletedTask;
    LibrarySnapshot snapshot = new("", Array.Empty<LibraryEntry>(), default, Array.Empty<string>(), null, false, null);
    HashSet<string> visiblePaths = new(Paths);
    int navigation, sortRevision;
    long selectionRevision;
    bool disposed;

    public MediaLibrary(string profile)
    {
        this.profile = Canonical(profile);
        storage = new(Path.Combine(this.profile, "folders.json"), () => new(Paths));
        try
        {
            foreach (var pair in storage.Read()) preferences[pair.Key] = pair.Value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { snapshot = snapshot with { Error = e.Message }; }
        Playlists = new(this.profile);
    }

    public PlaylistStore Playlists { get; }
    public LibrarySnapshot Snapshot { get { lock (gate) return snapshot; } }

    readonly SemaphoreSlim appendGate = new(1);

    public async Task<int> AppendSelectionAsync(string[] paths)
    {
        await appendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var files = await Task.Run(() => ExpandSelection(paths)).ConfigureAwait(false);
            if (files.Count > 0) Playlists.Add(files);
            return files.Count;
        }
        finally { appendGate.Release(); }
    }

    static List<string> ExpandSelection(string[] paths)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(Paths);
        var options = new EnumerationOptions {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        foreach (var path in paths)
        {
            var full = Canonical(path);
#if ANDROID
            if(HeadsetSources.IsNetwork(full)) {
                foreach(var entry in HeadsetSources.Expand(full)) if(seen.Add(entry)) files.Add(entry);
                continue;
            }
#endif
            if (File.Exists(full))
            {
                if (seen.Add(full)) files.Add(full);
                continue;
            }
            if (!Directory.Exists(full) || File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint)) continue;
            var videos = Directory.EnumerateFiles(full, "*", options)
                .Where(file => Extensions.Contains(Path.GetExtension(file))).OrderBy(file => file, Paths);
            foreach (var video in videos)
                if (seen.Add(video)) files.Add(video);
        }
        return files;
    }

    public Task NavigateAsync(string folder)
    {
        try { return OpenAsync(folder.Length == 0 ? "" : Canonical(folder), refresh: false); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        {
            lock (gate) snapshot = snapshot with { Error = e.Message };
            return Task.CompletedTask;
        }
    }

    public Task GoUpAsync()
    {
        lock (gate)
        {
            string child = snapshot.Folder;
            if (child.Length == 0) return Task.CompletedTask;
            return OpenAsync(
#if ANDROID
                HeadsetSources.IsRoot(child) ? "" :
#endif
                Path.GetDirectoryName(child) ?? "", refresh: false, focusFallback: child);
        }
    }

    public Task RefreshAsync()
    {
        lock (gate) return OpenAsync(snapshot.Folder, refresh: true);
    }

    public bool DetailedView
    {
        get { lock (gate) return Preferences(snapshot.Folder).DetailedView; }
    }

    public void ToggleDetailedView()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            string folder = snapshot.Folder;
            var next = Preferences(folder) with { DetailedView = !Preferences(folder).DetailedView };
            preferences[folder] = next;
            _ = Persist(folder, previous => previous with { DetailedView = next.DetailedView });
        }
    }

    public Task ToggleSortAsync(FolderSortKey column)
    {
        lock (gate) return SetSortAsync(snapshot.Sort.Toggle(column));
    }

    public Task SetSortAsync(FolderSort sort)
    {
        if (!Enum.IsDefined(sort.Key)) throw new ArgumentOutOfRangeException(nameof(sort));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            string folder = snapshot.Folder;
            if (snapshot.Sort == sort) return pendingWrites;
            preferences[folder] = Preferences(folder) with { Sort = sort };
            return Task.WhenAll(Persist(folder, previous => previous with { Sort = sort }), ApplySort(folder, sort));
        }
    }

    public Task<bool> ResetFolderSortsAsync()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach (string path in preferences.Keys.ToArray())
                preferences[path] = preferences[path] with { Sort = default };
            var write = QueueWrite(null, merged => {
                foreach (string path in merged.Keys.ToArray())
                {
                    var item = merged[path] with { Sort = default };
                    if (item.DetailedView && item.FocusedPath is null && item.SelectedPaths.Length == 0)
                        merged.Remove(path);
                    else merged[path] = item;
                }
            });
            return Finish(write, ApplySort(snapshot.Folder, default));
        }

        static async Task<bool> Finish(Task<bool> write, Task sorted)
        {
            await sorted.ConfigureAwait(false);
            return await write.ConfigureAwait(false);
        }
    }

    Task ApplySort(string folder, FolderSort sort)
    {
        var entries = snapshot.Entries;
        snapshot = snapshot with { Sort = sort, ReadingDurations = sort.Key == FolderSortKey.Duration && entries.Count > 1 };
        int revision = ++sortRevision;
        if (entries.Count < 2) return Task.CompletedTask;
        return Task.Run(() => {
            var sorted = SortEntries(entries, sort, revision);
            lock (gate)
                if (sorted is not null && !disposed && sortRevision == revision && Paths.Equals(snapshot.Folder, folder)
                    && ReferenceEquals(snapshot.Entries, entries))
                    snapshot = snapshot with { Entries = sorted, ReadingDurations = false };
        });
    }

    public void SetSelection(IEnumerable<string> paths, string? focusedPath = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (snapshot.Loading) return;
            var selected = paths.Select(Canonical).Where(visiblePaths.Contains).Distinct(Paths).ToArray();
            string? focus = focusedPath is null ? snapshot.FocusedPath : Canonical(focusedPath);
            if (focus is null || !visiblePaths.Contains(focus)) focus = selected.FirstOrDefault();
            if (Paths.Equals(snapshot.FocusedPath, focus) && snapshot.SelectedPaths.SequenceEqual(selected, Paths)) return;
            if (!snapshot.SelectedPaths.ToHashSet(Paths).SetEquals(selected)) selectionRevision++;
            string folder = snapshot.Folder;
            var next = Preferences(folder) with { SelectedPaths = selected, FocusedPath = focus };
            preferences[folder] = next;
            snapshot = snapshot with { SelectedPaths = Array.AsReadOnly(selected), FocusedPath = focus };
            _ = Persist(folder, previous => previous with { SelectedPaths = selected, FocusedPath = focus });
        }
    }

    public void ToggleSelection(string path)
    {
        path = Canonical(path);
        lock (gate)
        {
            var previous = snapshot.SelectedPaths;
            SetSelection(previous.Contains(path, Paths) ? previous.Where(item => !Paths.Equals(item, path)) : previous.Append(path), path);
        }
    }

    async Task OpenAsync(string folder, bool refresh, string? focusFallback = null)
    {
        Task<LibraryEntry[]> listing;
        int request;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            request = ++navigation;
            ++sortRevision;
            selectionRevision++;
            if (refresh || !listings.TryGetValue(folder, out listing!))
            {
                listing = Task.Run(() => ReadFolder(folder));
                listings[folder] = listing;
                if (listings.Count > 32)
                    listings.Remove(listings.Keys.First(key => !Paths.Equals(key, folder)));
            }
            var state = Preferences(folder);
            visiblePaths = new(Paths);
            snapshot = new(folder, Array.Empty<LibraryEntry>(), state.Sort, Array.AsReadOnly(state.SelectedPaths),
                    state.FocusedPath ?? focusFallback, true, null);
        }
        try
        {
            var entries = await listing.ConfigureAwait(false);
            var visible = await Task.Run(() => entries.Select(entry => entry.Path).ToHashSet(Paths)).ConfigureAwait(false);
            while (true)
            {
                FolderSort sort;
                int revision;
                lock (gate)
                {
                    if (request != navigation || disposed) return;
                    sort = Preferences(folder).Sort;
                    revision = sortRevision;
                }
                var sorted = await Task.Run(() => SortEntries(entries, sort, revision)).ConfigureAwait(false);
                lock (gate)
                {
                    if (request != navigation || disposed) return;
                    var state = Preferences(folder);
                    if (sorted is null || state.Sort != sort) continue;
                    var selection = state.SelectedPaths.Where(visible.Contains).ToArray();
                    string? focus = state.FocusedPath is { } existing && visible.Contains(existing) ? existing :
                        focusFallback is { } fallback && visible.Contains(fallback) ? fallback : selection.FirstOrDefault();
                    visiblePaths = visible;
                    snapshot = new(folder, sorted, sort, Array.AsReadOnly(selection), focus, false, null);
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            lock (gate)
            {
                if (listings.TryGetValue(folder, out var cached) && cached == listing) listings.Remove(folder);
                if (request == navigation && !disposed)
                    snapshot = new(folder, Array.Empty<LibraryEntry>(), Preferences(folder).Sort,
                        Array.Empty<string>(), null, false, e.Message);
            }
        }
    }

    Task Persist(string folder, Func<FolderPreferences, FolderPreferences> change) =>
        QueueWrite(folder, merged => merged[folder] = change(merged.GetValueOrDefault(folder, FolderPreferences.Default)));

    Task<bool> QueueWrite(string? folder, Action<Dictionary<string, FolderPreferences>> change)
    {
        var write = pendingWrites.ContinueWith(_ => {
            try
            {
                storage.Update(old => {
                    var merged = new Dictionary<string, FolderPreferences>(old, Paths);
                    change(merged);
                    return merged;
                });
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lock (gate)
                    if (folder is null || Paths.Equals(folder, snapshot.Folder)) snapshot = snapshot with { Error = e.Message };
                return false;
            }
        }, TaskScheduler.Default);
        pendingWrites = write;
        return write;
    }

    FolderPreferences Preferences(string folder) => preferences.GetValueOrDefault(folder, FolderPreferences.Default);

    internal Task<string?> AdjacentFileAsync(string file, int direction)
    {
        string folder = Path.GetDirectoryName(file) ?? "";
        FolderSort sort;
        lock (gate) sort = Preferences(folder).Sort;
        return Task.Run(() =>
        {
            try
            {
                var videos = ReadFolder(folder).Where(entry => !entry.IsDirectory).ToArray();
                var sorted = SortEntries(videos, sort, null)!;
                for (int i = 0; i < sorted.Count; i++)
                    if (Paths.Equals(sorted[i].Path, file))
                    {
                        int next = i + direction;
                        return next >= 0 && next < sorted.Count ? sorted[next].Path : null;
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            return null;
        });
    }

    IReadOnlyList<LibraryEntry>? SortEntries(IReadOnlyList<LibraryEntry> entries, FolderSort sort, int? revision)
    {
        var grouped = entries.OrderByDescending(entry => entry.IsDirectory);
        var names = StringComparer.CurrentCultureIgnoreCase;
        if (sort.Key == FolderSortKey.Duration)
        {
            // Read metadata off the UI thread. Stop queuing work when the folder or sort changes.
            foreach (var entry in entries)
            {
                if (revision.HasValue && Volatile.Read(ref sortRevision) != revision) return null;
                entry.ReadDuration();
            }
        }
        var sorted = sort.Key switch {
            FolderSortKey.Duration => ByNumber(entry => entry.ReadDuration()?.Ticks),
            FolderSortKey.Size => ByNumber(entry => entry.SizeBytes),
            FolderSortKey.Modified when sort.Descending => grouped.ThenByDescending(entry => entry.ModifiedUtc).ThenBy(entry => entry.Name, names),
            FolderSortKey.Modified => grouped.ThenBy(entry => entry.ModifiedUtc).ThenBy(entry => entry.Name, names),
            _ when sort.Descending => grouped.ThenByDescending(entry => entry.Name, names),
            _ => grouped.ThenBy(entry => entry.Name, names)
        };
        return Array.AsReadOnly(sorted.ThenBy(entry => entry.Path, Paths).ToArray());

        IOrderedEnumerable<LibraryEntry> ByNumber(Func<LibraryEntry, long?> value)
        {
            var knownFirst = grouped.ThenBy(entry => value(entry) is null);
            return (sort.Descending ? knownFirst.ThenByDescending(value) : knownFirst.ThenBy(value))
                .ThenBy(entry => entry.Name, names);
        }
    }

    static LibraryEntry[] ReadFolder(string folder)
    {
#if ANDROID
        if (folder.Length == 0) return HeadsetSources.Roots();
        if (HeadsetSources.IsNetwork(folder)) return HeadsetSources.List(folder);
#else
        if (folder.Length == 0)
            return Directory.GetLogicalDrives().Select(path => new LibraryEntry(path, path, true, default)).ToArray();
#endif
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = false
        };
        return new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options)
            .Where(item => item is DirectoryInfo || Extensions.Contains(item.Extension))
            .Select(item => new LibraryEntry(item.FullName, item.Name, item is DirectoryInfo, item.LastWriteTimeUtc) {
                SizeBytes = item is FileInfo file ? TryReadLength(file) : null,
                DirectoryCreatedUtc = item is DirectoryInfo ? item.CreationTimeUtc : null
            })
            .ToArray();
    }

    static long? TryReadLength(FileInfo file)
    {
        try { return file.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public RecycleConfirmation? PrepareRecycle(IEnumerable<string> paths)
    {
        try
        {
            var requested = new HashSet<string>(Paths);
            foreach (string path in paths)
            {
                if (!Path.IsPathFullyQualified(path)) return null;
                requested.Add(Canonical(path));
            }
            lock (gate)
            {
                if (disposed || snapshot.Loading || snapshot.Error is not null || snapshot.Folder.Length == 0
                    || requested.Count == 0 || !requested.SetEquals(snapshot.SelectedPaths)) return null;
                var entries = snapshot.Entries.Where(entry => requested.Contains(entry.Path)).ToArray();
                return entries.Length == requested.Count ? new(this, selectionRevision, entries) : null;
            }
        }
        catch (Exception e) when (IsFileError(e)) { return null; }
    }

    public async Task<IReadOnlyList<RecycleResult>> RecycleAsync(RecycleConfirmation confirmation,
        CancellationToken cancellationToken = default)
    {
        var requested = confirmation.Entries.Select(entry => entry.Path).ToArray();
        try { await recycleGate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            return Array.AsReadOnly(requested.Select(path => new RecycleResult(path, RecycleStatus.Cancelled)).ToArray());
        }
        try
        {
            lock (gate)
            {
                if (disposed || !ReferenceEquals(confirmation.Owner, this) || confirmation.Used
                    || confirmation.Revision != selectionRevision)
                    return requested.Select(path => new RecycleResult(path, RecycleStatus.Failed,
                        "Confirm the current selection before moving it to the Recycle Bin.")).ToArray();
                confirmation.Used = true;
            }
#if ANDROID
            var results = await Task.Run(() => Recycle(confirmation.Entries, cancellationToken)).ConfigureAwait(false);
#else
            if (!OperatingSystem.IsWindows())
                return requested.Select(path => new RecycleResult(path, RecycleStatus.Failed, "The Windows Recycle Bin is unavailable.")).ToArray();

            var results = await RecycleOnStaAsync(confirmation.Entries, cancellationToken).ConfigureAwait(false);
#endif
            if (results.Any(result => result.Status is RecycleStatus.Recycled or RecycleStatus.CoveredByParent))
            {
                Task refresh;
                lock (gate)
                {
                    listings.Clear();
                    var folder = snapshot.Folder;
                    foreach (var result in results.Where(result => result.Status == RecycleStatus.Recycled))
                        if (WindowsRecycleBin.Within(folder, result.Path))
                            folder = Path.GetDirectoryName(result.Path) ?? "";
                    refresh = disposed ? Task.CompletedTask : OpenAsync(folder, refresh: true);
                }
                await refresh.ConfigureAwait(false);
            }
            return results;
        }
        finally { recycleGate.Release(); }
    }

#if !ANDROID
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    Task<IReadOnlyList<RecycleResult>> RecycleOnStaAsync(IReadOnlyList<LibraryEntry> requested, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<IReadOnlyList<RecycleResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new Thread(() => {
            try { completion.SetResult(Recycle(requested, cancellationToken)); }
            catch (Exception e) { completion.SetException(e); }
        }) { IsBackground = true, Name = "Parallax Recycle Bin" };
        shell.SetApartmentState(ApartmentState.STA);
        shell.Start();
        return completion.Task;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
    IReadOnlyList<RecycleResult> Recycle(IReadOnlyList<LibraryEntry> entries, CancellationToken cancellationToken)
    {
        var paths = entries.Select(entry => entry.Path).ToArray();
        var candidates = new List<(int Index, string Path, bool IsDirectory)>();
        var results = new RecycleResult[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                results[i] = new(paths[i], RecycleStatus.Cancelled);
                continue;
            }
            try
            {
                if (!Path.IsPathFullyQualified(paths[i])) throw new IOException("A complete Windows path is required.");
                var item = WindowsRecycleBin.Validate(Canonical(paths[i]), profile);
                candidates.Add((i, item.Path, item.IsDirectory));
            }
            catch (Exception e) when (IsFileError(e)) { results[i] = new(paths[i], RecycleStatus.Failed, e.Message); }
        }
        var completed = new Dictionary<string, RecycleResult>(Paths);
        var folders = new Dictionary<string, RecycleResult>(Paths);
        foreach (var item in candidates.OrderBy(item => item.Path.Length))
        {
            RecycleResult outcome;
            if (completed.TryGetValue(item.Path, out var same))
                outcome = same with { Path = paths[item.Index] };
            else if (ParentWasRecycled(item.Path, folders))
                outcome = new(paths[item.Index], RecycleStatus.CoveredByParent);
            else if (cancellationToken.IsCancellationRequested) outcome = new(paths[item.Index], RecycleStatus.Cancelled);
            else
            {
                try
                {
                    var validated = WindowsRecycleBin.Validate(item.Path, profile);
                    var expected = entries[item.Index];
                    // The ticket covers the directory's current contents. NTFS can update its listed last-write
                    // time independently of the directory itself, so compare the creation timestamp instead.
                    bool changed = validated.IsDirectory != expected.IsDirectory
                        || (validated.IsDirectory
                            ? Directory.GetCreationTimeUtc(validated.Path) != expected.DirectoryCreatedUtc
                            : File.GetLastWriteTimeUtc(validated.Path) != expected.ModifiedUtc);
                    if (changed)
                        throw new IOException("This item changed after the folder was listed. Refresh and confirm it again.");
                    string recycledPath = WindowsRecycleBin.Move(item.Path, cancellationToken);
                    outcome = new(paths[item.Index], RecycleStatus.Recycled) { RecycledPath = recycledPath };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                { outcome = new(paths[item.Index], RecycleStatus.Cancelled); }
                catch (COMException e) when ((uint)e.HResult is 0x800704C7 or 0x80270000)
                { outcome = new(paths[item.Index], RecycleStatus.Cancelled, e.Message); }
                catch (Exception e) when (IsFileError(e)) { outcome = new(paths[item.Index], RecycleStatus.Failed, e.Message); }
            }
            results[item.Index] = outcome;
            completed[item.Path] = outcome;
            if (item.IsDirectory) folders[item.Path] = outcome;
        }
        return Array.AsReadOnly(results);
    }

    static bool ParentWasRecycled(string path, Dictionary<string, RecycleResult> folders)
    {
        for (string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            if (folders.TryGetValue(parent, out var outcome)
                && outcome.Status is RecycleStatus.Recycled or RecycleStatus.CoveredByParent) return true;
        return false;
    }

    static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or COMException or System.Security.SecurityException;

    static string Canonical(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public void Dispose()
    {
        Task flush;
        lock (gate) { disposed = true; ++sortRevision; flush = pendingWrites; }
        flush.GetAwaiter().GetResult();
    }
}
