namespace ParallaxPlayer;

// Implements the recycle operation used by MediaLibrary on Android shared storage.
internal static class WindowsRecycleBin
{
    const string TrashName = ".ParallaxTrash";
    internal static bool Within(string path,string folder) => path == folder ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    internal static (string Path,bool IsDirectory) Validate(string path,string profile)
    {
        string root = HeadsetSources.CanonicalPath(HeadsetSources.Storage);
        string canonical = HeadsetSources.CanonicalPath(path);
        var parts = Path.GetRelativePath(root,canonical).Split(Path.DirectorySeparatorChar);
        if (canonical != path || canonical == root || !Within(canonical,root) || parts[0] == "Android" ||
            parts.Contains(TrashName) || (profile.Length > 0 && Within(canonical,profile)))
            throw new IOException("이 위치는 휴지통으로 옮길 수 없습니다.");
        var attributes = File.GetAttributes(canonical);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("링크는 이동할 수 없습니다.");
        return (canonical,attributes.HasFlag(FileAttributes.Directory));
    }

    internal static string Move(string path,CancellationToken cancel)
    {
        var item = Validate(path,"");
        cancel.ThrowIfCancellationRequested();
        string trash = Path.Combine(Path.GetDirectoryName(path)!,TrashName,Guid.NewGuid().ToString("N"));
        if (HeadsetSources.CanonicalPath(trash) != trash) throw new IOException("휴지통 경로를 사용할 수 없습니다.");
        Directory.CreateDirectory(trash);
        string destination = Path.Combine(trash,Path.GetFileName(path));
        try {
            if (item.IsDirectory) Directory.Move(path,destination);
            else File.Move(path,destination);
        }
        catch { Directory.Delete(trash); throw; }
        return destination;
    }
}
