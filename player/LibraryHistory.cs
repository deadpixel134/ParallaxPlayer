using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ParallaxPlayer;

internal sealed class LibraryHistory : IDisposable
{
    internal const int DefaultComfortStrength = 20;
    sealed record Library(string[] RecentFiles, string[] FavoriteFolders, string? LastBrowsedFolder = null,
        int ListRows = 12, bool ExpandExplorer = true, int ComfortStrength = DefaultComfortStrength, int ComfortSensitivity = 0);
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    readonly string file;
    readonly string mutexName;
    Library library;
    Task save = Task.CompletedTask;
    readonly List<Func<Library, Library>> pending = [];
    volatile string? saveError;

    // Session and panel operations run on the application thread. Only the ordered
    // save tasks access disk after construction.
    internal LibraryHistory(string profile)
    {
        file = Path.Combine(Path.GetFullPath(profile), "library.json");
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(file.ToUpperInvariant()));
        mutexName = @"Local\ParallaxLibrary-" + Convert.ToHexString(key);
        try { library = Read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            library = new([], []);
            saveError = "목록을 읽을 수 없습니다. " + e.Message;
        }
    }

    internal IReadOnlyList<string> RecentFiles => library.RecentFiles;
    internal IReadOnlyList<string> FavoriteFolders => library.FavoriteFolders;
    internal string? LastBrowsedFolder => library.LastBrowsedFolder;
    internal int ComfortStrength => library.ComfortStrength;
    internal int ComfortSensitivity => library.ComfortSensitivity;
    internal void SetComfortStrength(int value)
    {
        if (value is >= 10 and <= 100 && value != ComfortStrength)
            Update(current => current with { ComfortStrength = value });
    }
    internal void SetComfortSensitivity(int value)
    {
        if (value is >= 0 and <= 2 && value != ComfortSensitivity)
            Update(current => current with { ComfortSensitivity = value });
    }
    internal int ListRows => library.ListRows;
    internal bool ExpandExplorer => library.ExpandExplorer;
    internal void SetListRows(int rows)
    {
        if (rows is not (8 or 12 or 16)) throw new ArgumentOutOfRangeException(nameof(rows));
        if (rows != library.ListRows) Update(current => current with { ListRows = rows });
    }
    internal void SetExpandExplorer(bool expand)
    {
        if (expand != library.ExpandExplorer) Update(current => current with { ExpandExplorer = expand });
    }
    internal string? SaveError => saveError;
    internal bool IsFavoriteFolder(string path) => !string.IsNullOrWhiteSpace(path)
        && library.FavoriteFolders.Contains(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), Paths);

    internal void RememberFile(string path)
    {
        path = Path.GetFullPath(path);
        Update(current => current with {
            RecentFiles = current.RecentFiles.Prepend(path).Distinct(Paths).Take(100).ToArray()
        });
    }

    internal void ToggleFavoriteFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool remove = IsFavoriteFolder(path);
        Update(current => current with {
            FavoriteFolders = remove
                ? current.FavoriteFolders.Where(p => !Paths.Equals(p, path)).ToArray()
                : current.FavoriteFolders.Prepend(path).Distinct(Paths).ToArray()
        });
    }

    internal void RemoveRecentFile(string path)
    {
        Update(current => current with {
            RecentFiles = current.RecentFiles.Where(p => !Paths.Equals(p, path)).ToArray()
        });
    }

    internal void ClearRecentFiles() => Update(current => current with { RecentFiles = [] });

    internal void RememberFolder(string path)
    {
        if (!Paths.Equals(path, library.LastBrowsedFolder))
            Update(current => current with { LastBrowsedFolder = path });
    }

    Library Read()
    {
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var stored = JsonSerializer.Deserialize<Library>(input);
            if (stored is { RecentFiles: not null, FavoriteFolders: not null })
                return new(stored.RecentFiles.Where(Path.IsPathFullyQualified).Distinct(Paths).Take(100).ToArray(),
                           stored.FavoriteFolders.Where(Path.IsPathFullyQualified).Distinct(Paths).ToArray(),
                           stored.LastBrowsedFolder is { } folder && (folder.Length == 0 || Path.IsPathFullyQualified(folder))
                               ? folder : null, stored.ListRows is 8 or 12 or 16 ? stored.ListRows : 12, stored.ExpandExplorer,
                           stored.ComfortStrength is >= 10 and <= 100 ? stored.ComfortStrength : DefaultComfortStrength,
                           stored.ComfortSensitivity is >= 0 and <= 2 ? stored.ComfortSensitivity : 0);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or ArgumentException) { }
        return new([], []);
    }

    void Update(Func<Library, Library> change)
    {
        library = change(library);
        save = save.ContinueWith(_ => {
            pending.Add(change);
            FlushPending();
        }, TaskScheduler.Default);
    }

    void FlushPending()
    {
        if (pending.Count == 0) return;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Persist();
                pending.Clear();
                saveError = null;
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 5)
                {
                    saveError = "목록을 저장하지 못했습니다. " + e.Message;
                    Console.Error.WriteLine(saveError);
                    return;
                }
                Thread.Sleep(25 << attempt);
            }
        }
    }

    void Persist()
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
#if ANDROID
            lock (string.Intern(mutexName))
#else
            using var mutex = new Mutex(false, mutexName);
            try { mutex.WaitOne(); }
            catch (AbandonedMutexException) { /* The previous process exited during a save. */ }
            try
#endif
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var merged = Read();
                foreach (var change in pending) merged = change(merged);
                File.WriteAllText(temp, JsonSerializer.Serialize(merged));
                File.Move(temp, file, true);
            }
#if !ANDROID
            finally { mutex.ReleaseMutex(); }
#endif
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        save.GetAwaiter().GetResult();
        FlushPending();
    }
}
