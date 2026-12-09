using ParallaxPlayer;

var profile = Directory.CreateTempSubdirectory("parallax-history-");
try
{
    var folder = Path.Combine(profile.FullName, "봄 촬영");
    var first = Path.Combine(folder, "고정 카메라 - 1회.mp4");
    var second = Path.Combine(folder, "고정 카메라 - 2회.mp4");
    using (var a = new LibraryHistory(profile.FullName))
    using (var b = new LibraryHistory(profile.FullName))
    {
        a.RememberFile(first);
        b.ToggleFavoriteFolder(folder);
        a.RememberFile(second);
        a.RememberFile(first);
        if (!a.RecentFiles.SequenceEqual([first, second]) ||
            !b.IsFavoriteFolder(folder + Path.DirectorySeparatorChar))
            throw new Exception("In-session selection or recency order changed");
    }
    using (var reopened = new LibraryHistory(profile.FullName))
    {
        if (!reopened.RecentFiles.SequenceEqual([first, second]) ||
            !reopened.FavoriteFolders.SequenceEqual([folder]))
            throw new Exception("A concurrent window overwrote the other window's changes");
        reopened.ToggleFavoriteFolder(folder);
    }
    using (var reopened = new LibraryHistory(profile.FullName))
        if (reopened.FavoriteFolders.Count != 0 || reopened.RecentFiles.Count != 2)
            throw new Exception("Removing a favorite affected recent files");
    using (var blocked = new LibraryHistory(profile.FullName))
    {
        using (File.Open(Path.Combine(profile.FullName, "library.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            blocked.RememberFile(Path.Combine(folder, "3회.mp4"));
            if (!SpinWait.SpinUntil(() => blocked.SaveError != null, 5000))
                throw new Exception("Missing save error while the profile is locked");
        }
        blocked.RememberFile(Path.Combine(folder, "4회.mp4"));
    }
    using (var reopened = new LibraryHistory(profile.FullName))
    {
        if (!reopened.RecentFiles.Select(Path.GetFileName).Take(2).SequenceEqual(["4회.mp4", "3회.mp4"]))
            throw new Exception("Recent file lost after transient lock");
        reopened.RemoveRecentFile(second);
        if (reopened.RecentFiles.Contains(second)) throw new Exception("Removal failed");
        reopened.ToggleFavoriteFolder(folder);
        reopened.ClearRecentFiles();
    }
    using (var reopened = new LibraryHistory(profile.FullName))
        if (reopened.RecentFiles.Count != 0 || !reopened.IsFavoriteFolder(folder))
            throw new Exception("Clearing history affected favorites");
    File.WriteAllText(Path.Combine(profile.FullName, "library.json"), "{");
    using var recovered = new LibraryHistory(profile.FullName);
    if (recovered.RecentFiles.Count != 0) throw new Exception("Damaged profile did not recover");
    recovered.RememberFile(second);
    Console.WriteLine("PASS: Korean titles, recency order, favorites, reload, concurrent writers, failed-save retry, remove and clear recent files, damaged profile");
}
finally { profile.Delete(recursive: true); }
