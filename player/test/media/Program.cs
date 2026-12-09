using ParallaxPlayer;
using System.Runtime.Versioning;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}

static void Refuses(Action action, string description)
{
    try { action(); }
    catch (IOException) { return; }
    throw new Exception(description);
}

[SupportedOSPlatform("windows")]
static bool RestoreExactBinItem(string source, string? recycledPath)
{
    bool found = false;
    Exception? error = null;
    var shellThread = new Thread(InspectBin);
    shellThread.SetApartmentState(ApartmentState.STA);
    shellThread.Start();
    shellThread.Join();
    if (error is not null) throw new Exception("Could not inspect the Windows Recycle Bin.", error);
    if (!found) return false;
    return SpinWait.SpinUntil(() => File.Exists(source) || Directory.Exists(source), TimeSpan.FromSeconds(10));

    void InspectBin()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic bin = shell.NameSpace(10);
            dynamic entries = bin.Items();
            for (int i = 0; i < entries.Count; i++)
            {
                dynamic entry = entries.Item(i);
                string? parent = entry.ExtendedProperty("System.Recycle.DeletedFrom") as string;
                if (!string.Equals(parent, Path.GetDirectoryName(source), StringComparison.OrdinalIgnoreCase)) continue;
                if (recycledPath is not null && !string.Equals((string)entry.Path, recycledPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                string? name = entry.ExtendedProperty("System.FileName") as string ?? (string)entry.Name;
                if (recycledPath is null && !string.Equals(name, Path.GetFileName(source), StringComparison.OrdinalIgnoreCase))
                    continue;
                entry.InvokeVerb("undelete");
                found = true;
                break;
            }
        }
        catch (Exception e) { error = e; }
    }
}

string root = Directory.CreateTempSubdirectory("ParallaxMediaTests-").FullName;
string profile = Path.Combine(root, "profile");
string first = Directory.CreateDirectory(Path.Combine(root, "한국어 첫 폴더")).FullName;
string second = Directory.CreateDirectory(Path.Combine(root, "한국어 두 번째 폴더")).FullName;
static string Write(string folder, string name)
{
    string path = Path.Combine(folder, name);
    File.WriteAllText(path, "Disposable Parallax model test.");
    return path;
}
var tree = Directory.CreateDirectory(Path.Combine(root, "Playlist tree")).FullName;
var nestedFolder = Directory.CreateDirectory(Path.Combine(tree, "A", "B")).FullName;
var leaf = Write(nestedFolder, "Scene.MKV");
var top = Write(tree, "Wide.mp4");
var loose = Write(root, "Intro.webm");
Write(nestedFolder, "Notes.txt");
using (var scan = new MediaLibrary(profile))
{
    scan.Playlists.Add([loose]);
    Check(await scan.AppendSelectionAsync([tree, leaf, loose]) == 3, "Mixed folder and file expansion");
    Check(scan.Playlists.Current.Select(e => e.Path).SequenceEqual(new[]{loose,leaf,top,loose}), "Append order and overlap");
    var empty = Directory.CreateDirectory(Path.Combine(tree, "Empty")).FullName;
    Check(await scan.AppendSelectionAsync([empty]) == 0 && scan.Playlists.Current.Count == 4, "Empty folder");
}
var a = Write(first, "서울 01.mp4");
var b = Write(first, "서울 02.mp4");
var c = Write(second, "부산 01.mp4");
var d = Write(second, "부산 02.mp4");
File.SetLastWriteTimeUtc(a, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
File.SetLastWriteTimeUtc(b, new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));
Write(first, "ignored.txt");
if (OperatingSystem.IsWindows())
{
    File.SetAttributes(Write(first, "hidden.mp4"), FileAttributes.Hidden);
    var system = Directory.CreateDirectory(Path.Combine(first, "system folder")).FullName;
    File.SetAttributes(system, File.GetAttributes(system) | FileAttributes.System);
}

using (var library = new MediaLibrary(profile))
{
    await library.NavigateAsync(first);
    library.SetSelection([a, b], b);
    await library.SetSortAsync(new(FolderSortKey.Modified, true));
    Check(library.Snapshot.Entries.Select(entry => entry.Path).SequenceEqual([b, a]), "Modified descending");
    Check(library.Snapshot.SelectedPaths.SequenceEqual([a, b]) && library.Snapshot.FocusedPath == b,
        "Sort changed multiselect or focus");
    await library.NavigateAsync(second + Path.DirectorySeparatorChar + ".");
    await library.SetSortAsync(new(FolderSortKey.Name, false));
    await library.NavigateAsync(first);
    Check(library.Snapshot.FocusedPath == b && library.Snapshot.SelectedPaths.Count == 2, "Navigation selection restore");
    var added = Write(first, "서울 03.mp4");
    await library.NavigateAsync(second);
    await library.NavigateAsync(first);
    Check(library.Snapshot.Entries.Count == 2, "Navigating back unexpectedly enumerated the cached folder");
    await library.RefreshAsync();
    Check(library.Snapshot.Entries.Any(entry => entry.Path == added), "Refresh left cached results stale");

    var playlists = library.Playlists;
    playlists.Add([a, c, b, d, Path.Combine(first, "missing.mp4")]);
    Guid secondId = playlists.Current[1].Id;
    Check(playlists.Move(secondId, 3), "Move existing queue item");
    playlists.Remove([playlists.Current[2].Id]);
    await playlists.SaveAsAsync("한국어 재생목록");
    Check(playlists.Current.Select(entry => entry.Path).SequenceEqual([a, b, c, Path.Combine(first, "missing.mp4")]),
        "Add, reorder, remove, or save discarded a missing entry");
}

using (var library = new MediaLibrary(profile))
{
    await library.NavigateAsync(first);
    Check(library.Snapshot.Sort == new FolderSort(FolderSortKey.Modified, true) && library.Snapshot.FocusedPath == b,
        "First folder preferences after restart");
    Check(library.Snapshot.SelectedPaths.SequenceEqual([a, b]), "Selection after restart");
    await library.NavigateAsync(second);
    Check(library.Snapshot.Sort == new FolderSort(FolderSortKey.Name, false)
        && library.Snapshot.Entries.First().Path == c, "Opposite second-folder sort after restart");
    var playlists = library.Playlists;
    Check(await playlists.LoadAsync("한국어 재생목록"), "Load saved playlist after restart");
    var queue = new QueuePlayback(playlists);
    async Task<PlaylistEntry?> Find(QueuePlayback.Request request) =>
        queue.ProbeAsync(request) is { } probe ? queue.Apply(await probe) : null;
    Check((await Find(new(null, 0)))?.Path == a && (await Find(new(null, 1)))?.Path == b
        && (await Find(new(null, -1)))?.Path == a,
        "Queue start, next and previous");
    Check((await Find(new(playlists.Current[2].Id, 0)))?.Path == c && await Find(new(null, 1)) is null
        && playlists.Current.Count == 4, "End of queue skips and preserves missing saved entries");
    var eof = new QueuePlayback.Request(null, 1, Automatic: true);
    var stopped = await queue.ProbeAsync(eof)!;
    Check(queue.Apply(stopped) is null && stopped.Missing == 1, "EOF probe wrapped the queue or lost a missing item");
    playlists.Add([d]);
    Check(!queue.IsCurrent(stopped) && (await Find(eof))?.Path == d, "Stale EOF probe was not replaced");
    playlists.Remove([playlists.Current[^1].Id]);
    var guardedQueue = new QueuePlayback(playlists, path => path == a
        ? throw new UnauthorizedAccessException() : File.GetAttributes(path));
    var skipped = await guardedQueue.ProbeAsync(new(null, 0))!;
    Check(guardedQueue.Apply(skipped)?.Path == b && skipped.Inaccessible == 1 && skipped.Missing == 0,
        "Inaccessible queue item was reported missing");
    using var concurrent = new MediaLibrary(profile);
    concurrent.Playlists.Add([d]);
    await Task.WhenAll(playlists.SaveAsAsync("A"), concurrent.Playlists.SaveAsAsync("B"));
    Check(await concurrent.Playlists.LoadAsync("A") && concurrent.Playlists.Saved.Contains("B"),
        "Concurrent user changes lost one saved playlist");
    Check(await playlists.DeleteSavedAsync("A") && !await playlists.DeleteSavedAsync("Missing"),
        "Delete saved playlist");
    Check(File.Exists(a) && File.Exists(b) && File.Exists(c) && File.Exists(d), "Playlist operations changed media");
    await concurrent.NavigateAsync(first);
    await Task.WhenAll(concurrent.SetSortAsync(new(FolderSortKey.Name, true)),
                       library.SetSortAsync(new(FolderSortKey.Modified, false)));
    using (var reopened = new MediaLibrary(profile))
    {
        await reopened.NavigateAsync(first);
        Check(reopened.Snapshot.Sort == new FolderSort(FolderSortKey.Name, true), "Concurrent first folder update lost");
        await reopened.NavigateAsync(second);
        Check(reopened.Snapshot.Sort == new FolderSort(FolderSortKey.Modified, false), "Concurrent second folder update lost");
    }

    if (OperatingSystem.IsWindows())
    {
        string trashFolder = Directory.CreateDirectory(Path.Combine(second, "Disposable folder")).FullName;
        string child = Write(trashFolder, "child.mp4");
        string nested = Write(Directory.CreateDirectory(Path.Combine(trashFolder, "nested")).FullName, "nested.mp4");
        string separate = Write(second, "Disposable separate.mp4");
        string sibling = Write(second, "Keep sibling.mp4");
        File.WriteAllBytes(separate, [0, 1, 255, 92]);
        File.WriteAllBytes(child, [12, 30, 64]);
        File.WriteAllBytes(nested, [9, 27, 81, 243, 0]);
        Refuses(() => WindowsRecycleBin.Validate(Path.GetPathRoot(root)!, profile), "Drive root accepted");
        Refuses(() => WindowsRecycleBin.Validate(@"\\invalid-network\share\file.mp4", profile), "UNC accepted");
        Refuses(() => WindowsRecycleBin.Validate(profile, profile), "Profile accepted");
        const string explorerPolicy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        const string volume = "{b78d5814-cc3c-4b53-9c6c-0d05997787b1}";
        const string recycleVolume = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volume;
        var registry = new Dictionary<(bool Machine, string Key, string Name), object>();
        object? ReadSetting(bool machine, string key, string name) => registry.GetValueOrDefault((machine, key, name));
        registry[(true, explorerPolicy, "NoRecycleFiles")] = 1;
        Refuses(() => WindowsRecycleBin.CheckPolicy(separate, volume, ReadSetting), "Machine group policy accepted");
        registry.Clear();
        registry[(false, explorerPolicy, "NoRecycleFiles")] = 1;
        Refuses(() => WindowsRecycleBin.CheckPolicy(separate, volume, ReadSetting), "User group policy accepted");
        registry.Clear();
        registry[(false, recycleVolume, "NukeOnDelete")] = 1;
        Refuses(() => WindowsRecycleBin.CheckPolicy(separate, volume, ReadSetting), "Disabled volume accepted");
        registry.Clear();
        registry[(false, recycleVolume, "MaxCapacity")] = 0;
        Refuses(() => WindowsRecycleBin.CheckPolicy(separate, volume, ReadSetting), "Zero capacity accepted");
        registry[(false, recycleVolume, "MaxCapacity")] = 1;
        WindowsRecycleBin.CheckPolicy(trashFolder, volume, ReadSetting);
        string tooLarge = Path.Combine(second, "Oversize.mp4");
        using (var oversize = File.Create(tooLarge)) oversize.SetLength(1024 * 1024 + 1);
        Refuses(() => WindowsRecycleBin.CheckPolicy(tooLarge, volume, ReadSetting), "Oversize file accepted");
        var quotaFolder = Directory.CreateDirectory(Path.Combine(second, "Quota folder")).FullName;
        var quotaNested = Directory.CreateDirectory(Path.Combine(quotaFolder, "Quota child")).FullName;
        using (var direct = File.Create(Path.Combine(quotaFolder, "first.mp4"))) direct.SetLength(512 * 1024);
        using (var deep = File.Create(Path.Combine(quotaNested, "second.mp4"))) deep.SetLength(512 * 1024 + 1);
        Refuses(() => WindowsRecycleBin.CheckPolicy(quotaFolder, volume, ReadSetting), "Oversize folder accepted");
        const uint recycleIfPossible = 0x80;
        const int abort = unchecked((int)0x80004004);
        using var shellCancellation = new CancellationTokenSource();
        var sink = new WindowsRecycleBin.RecycleProgress(shellCancellation.Token);
        Check(sink.PreDeleteItem(recycleIfPossible, IntPtr.Zero) == 0 && !sink.Blocked, "Shell recycle rejected");
        Check(sink.PreDeleteItem(0, IntPtr.Zero) == abort && sink.Blocked, "Shell permanent deletion accepted");
        shellCancellation.Cancel();
        sink = new WindowsRecycleBin.RecycleProgress(shellCancellation.Token);
        Check(sink.PreDeleteItem(recycleIfPossible, IntPtr.Zero) == abort && sink.Cancelled && !sink.Blocked,
            "Cancellation at the Shell callback was ignored");
        Console.WriteLine("Validated fake registry policy, file and nested folder sizing, and Shell permanent-delete and cancellation vetoes.");
        var link = Path.Combine(first, "Link to synthetic sibling");
        try { Directory.CreateSymbolicLink(link, second); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("Skipped creating a synthetic link because Windows denied the request.");
        }
        if (Directory.Exists(link))
        {
            Refuses(() => WindowsRecycleBin.Validate(Path.Combine(link, Path.GetFileName(sibling)), profile),
                "Link traversal accepted");
            Directory.Delete(link);
            Console.WriteLine("Validated link traversal refusal without calling the Shell.");
        }
        await library.RefreshAsync();
        string locked = Write(second, "Locked.mp4");
        await library.RefreshAsync();
        library.SetSelection([locked]);
        var lockedTicket = library.PrepareRecycle([locked])!;
        IReadOnlyList<RecycleResult> lockedResults;
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var lockQueue = new PlaylistStore(profile);
            lockQueue.Add([locked, c]);
            var lockPlayback = new QueuePlayback(lockQueue);
            var lockProbe = await lockPlayback.ProbeAsync(new(null, 0))!;
            Check(lockProbe.Inaccessible == 1 && lockProbe.Missing == 0 && lockPlayback.Apply(lockProbe)?.Path == c,
                "Queue did not distinguish the locked item and advance to the readable one");
            lockedResults = await library.RecycleAsync(lockedTicket);
        }
        if (!File.Exists(locked))
            RestoreExactBinItem(locked, lockedResults.Single().RecycledPath);
        Check(lockedResults.Single().Status is RecycleStatus.Failed or RecycleStatus.Cancelled
            && File.ReadAllText(locked) == "Disposable Parallax model test.", "The Shell moved an exclusively locked file");
        Console.WriteLine($"Exclusively locked synthetic file stayed in place ({lockedResults.Single().Status}).");
        library.SetSelection([separate]);
        Check(library.PrepareRecycle([child]) is null && library.PrepareRecycle([separate, sibling]) is null,
            "Hidden or unselected items could bypass confirmation");
        var stale = library.PrepareRecycle([separate])!;
        library.SetSelection([sibling]);
        Check((await library.RecycleAsync(stale)).Single().Status == RecycleStatus.Failed && File.Exists(separate),
            "Changed selection did not invalidate confirmation");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Check((await library.RecycleAsync(library.PrepareRecycle([sibling])!, cancelled.Token)).Single().Status == RecycleStatus.Cancelled
            && File.Exists(sibling), "Cancelled recycle affected a file");
        var changed = library.PrepareRecycle([sibling])!;
        File.SetLastWriteTimeUtc(sibling, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Check((await library.RecycleAsync(changed)).Single().Status == RecycleStatus.Failed && File.Exists(sibling),
            "Changed fixture was accepted from a stale folder listing");
        library.SetSelection([trashFolder, separate]);
        var ticket = library.PrepareRecycle([trashFolder, separate])!;
        Check(ticket.IncludesDirectoryContents, "The confirmation did not disclose that folder contents are included");
        Directory.SetLastWriteTimeUtc(trashFolder, new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        string addedAfterConfirm = Write(Path.GetDirectoryName(nested)!, "added after confirmation.mp4");
        var results = await library.RecycleAsync(ticket);
        try
        {
            foreach (var result in results) Console.WriteLine($"{result.Status} {Path.GetFileName(result.Path)} {result.Error}");
            Check(results.Count == 2 && results.All(result => result.Status == RecycleStatus.Recycled && result.RecycledPath is not null),
                "Windows did not return a physical Recycle Bin item for both fixtures.");
            Check((await library.RecycleAsync(ticket)).All(result => result.Status == RecycleStatus.Failed), "Confirmation ticket replay");
            Check(File.Exists(sibling) && !Directory.Exists(trashFolder) && !File.Exists(separate), "Recycle affected unselected paths");
            Check(library.Snapshot.Entries.All(entry => entry.Path != separate && entry.Path != trashFolder),
                "Visible state was stale after recycling");
        }
        finally
        {
            var failedRestores = new List<string>();
            foreach (var result in results)
            {
                if (File.Exists(result.Path) || Directory.Exists(result.Path)) continue;
                bool restored = RestoreExactBinItem(result.Path, result.RecycledPath);
                if (!restored && result.RecycledPath is not null)
                    RestoreExactBinItem(result.Path, null); // Restore the exact fixture even if the COM path differs.
                if (restored) Console.WriteLine($"Verified Shell Recycle Bin membership and restored {Path.GetFileName(result.Path)}.");
                else failedRestores.Add(Path.GetFileName(result.Path));
            }
            Check(failedRestores.Count == 0, $"Could not verify and restore exact bin items: {string.Join(", ", failedRestores)}");
        }
        Check(File.ReadAllBytes(separate).SequenceEqual(new byte[] { 0, 1, 255, 92 })
            && File.ReadAllBytes(child).SequenceEqual(new byte[] { 12, 30, 64 })
            && File.ReadAllBytes(nested).SequenceEqual(new byte[] { 9, 27, 81, 243, 0 })
            && File.ReadAllText(addedAfterConfirm) == "Disposable Parallax model test.",
            "File or child bytes changed during restoration");
        Console.WriteLine("Restored standalone file and directory contents, including a nested file added after confirmation.");
    }
}

Directory.Delete(root, recursive: true);
Console.WriteLine("Media library checks passed. Removed the synthetic directory.");
