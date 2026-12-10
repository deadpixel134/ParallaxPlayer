namespace ParallaxPlayer;

public sealed record PlaylistEntry(Guid Id, string Path);

public sealed class PlaylistStore
{
    sealed record SavedPlaylist(string Name, PlaylistEntry[] Entries);
    sealed record SavedLists(SavedPlaylist[] Lists);

    readonly object gate = new();
    readonly SemaphoreSlim storageGate = new(1);
    readonly LibraryProfileFile<SavedLists> storage;
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    IReadOnlyList<PlaylistEntry> current = Array.Empty<PlaylistEntry>();
    IReadOnlyList<string> saved = Array.Empty<string>();
    string? error;

    public PlaylistStore(string profile)
    {
        storage = new(Path.Combine(profile, "playlists.json"), () => new([]));
        try { UpdateNames(storage.Read()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
    }

    public IReadOnlyList<PlaylistEntry> Current { get { lock (gate) return current; } }
    public IReadOnlyList<string> Saved { get { lock (gate) return saved; } }
    public string? Error { get { lock (gate) return error; } }

    public void Add(IEnumerable<string> paths)
    {
        var batch = paths.Select(path => new PlaylistEntry(Guid.NewGuid(), Path.GetFullPath(path))).ToArray();
        lock (gate) SetCurrent(current.Concat(batch));
    }

    public void Remove(IEnumerable<Guid> ids)
    {
        var remove = ids.ToHashSet();
        lock (gate) SetCurrent(current.Where(entry => !remove.Contains(entry.Id)));
    }

    public bool Move(Guid id, int index)
    {
        lock (gate)
        {
            var entries = current.ToList();
            int previous = entries.FindIndex(entry => entry.Id == id);
            if (previous < 0 || index < 0 || index >= entries.Count) return false;
            var entry = entries[previous];
            entries.RemoveAt(previous);
            entries.Insert(index, entry);
            SetCurrent(entries);
            return true;
        }
    }

    public void Clear() { lock (gate) SetCurrent([]); }

    public void SaveAs(string name) => SaveAsAsync(name).GetAwaiter().GetResult();
    public bool Load(string name) => LoadAsync(name).GetAwaiter().GetResult();
    public bool DeleteSaved(string name) => DeleteSavedAsync(name).GetAwaiter().GetResult();

    public async Task SaveAsAsync(string name)
    {
        name = ValidateName(name);
        PlaylistEntry[] entries;
        lock (gate) entries = current.ToArray();
        await storageGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var updated = await Task.Run(() => storage.Update(old => new(old.Lists
                .Where(list => !Names.Equals(list.Name, name)).Append(new(name, entries)).ToArray()))).ConfigureAwait(false);
            lock (gate) UpdateNames(updated);
        }
        finally { storageGate.Release(); }
    }

    public async Task<bool> LoadAsync(string name)
    {
        name = ValidateName(name);
        await storageGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var lists = await Task.Run(storage.Read).ConfigureAwait(false);
            var playlist = lists.Lists.FirstOrDefault(list => Names.Equals(list.Name, name));
            lock (gate)
            {
                UpdateNames(lists);
                if (playlist is null) return false;
                SetCurrent(playlist.Entries);
                return true;
            }
        }
        finally { storageGate.Release(); }
    }

    public async Task<bool> DeleteSavedAsync(string name)
    {
        name = ValidateName(name);
        await storageGate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool removed = false;
            var updated = await Task.Run(() => storage.Update(old => {
                var kept = old.Lists.Where(list => !Names.Equals(list.Name, name)).ToArray();
                removed = kept.Length != old.Lists.Length;
                return new(kept);
            })).ConfigureAwait(false);
            lock (gate) UpdateNames(updated);
            return removed;
        }
        finally { storageGate.Release(); }
    }

    void SetCurrent(IEnumerable<PlaylistEntry> entries) => current = Array.AsReadOnly(entries.ToArray());

    void UpdateNames(SavedLists lists)
    {
        saved = Array.AsReadOnly(lists.Lists.Select(list => list.Name).Order(Names).ToArray());
        error = null;
    }

    static string ValidateName(string name)
    {
        name = name.Trim();
        return name.Length is > 0 and <= 100 && !name.Any(char.IsControl) ? name
            : throw new ArgumentException("Choose a playlist name from 1 to 100 characters.", nameof(name));
    }
}

internal sealed class QueuePlayback(PlaylistStore playlists, Func<string, FileAttributes>? probeFile = null)
{
    internal readonly record struct Request(Guid? StartId, int Direction, bool Automatic = false);
    internal sealed record Probe(IReadOnlyList<PlaylistEntry> Entries, int Index, int Missing, int Inaccessible);

    readonly Func<string, FileAttributes> inspect = probeFile ?? InspectFile;
    Guid? current;
    Guid? nextWhenRemoved;
    Guid? previousWhenRemoved;

    public Guid? CurrentId => current;

    public Task<Probe>? ProbeAsync(Request request, CancellationToken cancellationToken = default)
    {
        var entries = playlists.Current;
        int start = request.Direction == 0
            ? request.StartId is null ? 0 : IndexOf(entries, request.StartId)
            : current is null ? -1 : StepPosition(entries, request.Direction);
        if (!request.Automatic && (start < 0 || start >= entries.Count)) return null;
        int direction = request.Direction < 0 ? -1 : 1;
        return Task.Run(() => Find(entries, start, direction, cancellationToken), cancellationToken);
    }

    public bool IsCurrent(Probe probe) => ReferenceEquals(probe.Entries, playlists.Current);

    public PlaylistEntry? Apply(Probe probe) => probe.Index < 0 ? null : Select(probe.Entries, probe.Index);

    int StepPosition(IReadOnlyList<PlaylistEntry> entries, int direction)
    {
        int index = IndexOf(entries, current);
        return index >= 0 ? index + direction : IndexOf(entries, direction > 0 ? nextWhenRemoved : previousWhenRemoved);
    }

    public void Stop() => current = null;

    Probe Find(IReadOnlyList<PlaylistEntry> entries, int position, int direction, CancellationToken cancellationToken)
    {
        int missing = 0, inaccessible = 0;
        for (int i = position; i >= 0 && i < entries.Count; i += direction)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if ((inspect(entries[i].Path) & FileAttributes.Directory) == 0)
                    return new(entries, i, missing, inaccessible);
                missing++;
            }
            catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
            { missing++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
            { inaccessible++; }
        }
        return new(entries, -1, missing, inaccessible);
    }

    static FileAttributes InspectFile(string path)
    {
#if ANDROID
        if(HeadsetSources.IsNetwork(path))return HeadsetSources.Inspect(path);
#endif
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) != 0) return attributes;
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return attributes;
    }

    PlaylistEntry Select(IReadOnlyList<PlaylistEntry> entries, int index)
    {
        current = entries[index].Id;
        previousWhenRemoved = index > 0 ? entries[index - 1].Id : null;
        nextWhenRemoved = index + 1 < entries.Count ? entries[index + 1].Id : null;
        return entries[index];
    }

    static int IndexOf(IReadOnlyList<PlaylistEntry> entries, Guid? id)
    {
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].Id == id) return i;
        return -1;
    }
}
