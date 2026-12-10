using System.Security.Cryptography;
using System.Text;

namespace ParallaxPlayer;

// Playlist and history entries refer to local keys. A DLNA object can acquire a
// new title or playback URL without changing the key already saved on disk.
internal sealed class NetworkCatalog
{
    readonly object gate = new();
    readonly LibraryProfileFile<Dictionary<string, SourceItem>> file;
    Dictionary<string, SourceItem> entries;
    internal string Root { get; }

    internal NetworkCatalog(string profile)
    {
        Root = Path.Combine(profile, "network");
        Directory.CreateDirectory(Root);
        file = new(Path.Combine(profile, "network-sources.json"), () => new());
        entries = file.Read();
    }

    internal SourceItem? Lookup(string key)
    {
        lock (gate) return entries.GetValueOrDefault(key);
    }

    internal KeyValuePair<string, SourceItem>[] Roots()
    {
        lock (gate) return entries.Where(p => Path.GetDirectoryName(p.Key) == Root).ToArray();
    }

    static (string, string?, bool) Identity(SourceItem item) =>
        (item.Endpoint, item.ObjectId, item.Directory);

    internal KeyValuePair<string, SourceItem>[] Store(string parent, IReadOnlyList<SourceItem> children, bool fullListing = false)
    {
        lock (gate)
        {
            var siblings = entries.Where(p => Path.GetDirectoryName(p.Key) == parent).ToArray();
            var byId = siblings.ToLookup(p => Identity(p.Value));
            var byUrl = siblings.Where(p => p.Value.ObjectId == null).ToLookup(p => (p.Value.Address, p.Value.Directory));
            var byTitle = siblings.Where(p => p.Value.ObjectId == null).ToLookup(p => (p.Value.Name, p.Value.Directory));
            var urlCounts = children.ToLookup(n => n.Address);
            var titleCounts = children.ToLookup(n => (n.Name, n.Directory));
            var result = new List<KeyValuePair<string, SourceItem>>();
            var changes = new Dictionary<string, SourceItem>();
            foreach (var node in children)
            {
                var existing = byId[Identity(node)].FirstOrDefault().Key;
                // Older releases only recorded the resource URL for DLNA files.
                // Match a unique old title only when the complete folder is known.
                if (existing == null && node.ControlUrl != null)
                {
                    var urls = byUrl[(node.Address, false)].ToArray();
                    if (urls.Length == 1 && urlCounts[node.Address].Count() == 1) existing = urls[0].Key;
                    if (existing == null && fullListing && titleCounts[(node.Name, false)].Count() == 1)
                    {
                        var legacy = byTitle[(node.Name, false)].ToArray();
                        if (legacy.Length == 1 && !urlCounts.Contains(legacy[0].Value.Address)) existing = legacy[0].Key;
                    }
                }
                string key = existing ?? NewKey(parent, node);
                var old = entries.GetValueOrDefault(key);
                var saved = node with { FirstAddress = old?.FirstAddress ??
                    (node.ControlUrl != null && old != null && old.Address != node.Address ? old.Address : null) };
                if (node.Directory) Directory.CreateDirectory(key);
                else if (!File.Exists(key)) { using var marker = File.Open(key, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite); }
                result.Add(new(key, saved));
                if (old == null ||
                    (old with { Captions = null }) != (saved with { Captions = null }) ||
                    !(old.Captions ?? []).SequenceEqual(node.Captions ?? [])) changes[key] = saved;
            }
            if (changes.Count > 0)
                entries = file.Update(all => { foreach (var p in changes) all[p.Key] = p.Value; return all; });
            return result.ToArray();
        }
    }

    internal string[] Expand(string root, Func<string,LibraryEntry[]> list)
    {
        var pending = new Stack<(string Key,string Relative)>();
        var files = new List<(string Relative,string Key)>();
        var visited = new HashSet<(string,string?)>();
        pending.Push((root,""));
        while (pending.TryPop(out var current))
        {
            var item = Lookup(current.Key);
            if (item is { Directory: false }) { files.Add((current.Relative,current.Key)); continue; }
            if (item != null && !visited.Add((item.Endpoint,item.ObjectId))) continue;
            LibraryEntry[] children;
            try { children = list(current.Key); }
            catch (Exception ex) when (current.Key != root && Inaccessible(ex)) { continue; }
            foreach (var child in children)
                pending.Push((child.Path,current.Relative + "\\" + child.Name));
        }
        return files.OrderBy(f => f.Relative,StringComparer.OrdinalIgnoreCase).Select(f => f.Key).ToArray();
    }

    static bool Inaccessible(Exception? error)
    {
        for (; error != null; error = error.InnerException)
            if (error is UnauthorizedAccessException or DirectoryNotFoundException or FileNotFoundException ||
                error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized
                    or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone }) return true;
        return false;
    }

    static string NewKey(string parent, SourceItem node)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node.Endpoint + "\n" + node.ObjectId)))[..16];
        string name = string.Concat(node.Name.Select(c => c == '/' || c == '\\' || char.IsControl(c) ? '_' : c));
        while (Encoding.UTF8.GetByteCount(name) > 170) name = name[..^1];
        return Path.Combine(parent, hash + "-" + name);
    }

    internal string DisplayPath(string key) =>
        key == Root ? "네트워크" : Lookup(key)?.DisplayAddress ?? key.Replace('\\','/');

    internal FileAttributes Inspect(string key, Action<Uri,bool> openShare)
    {
        if (key == Root) return FileAttributes.Directory;
        try
        {
            var item = ResolveDlna(key);
            var uri = new Uri(item.Address);
            if (uri.Scheme == "smb") openShare(uri,item.Directory);
            else if (!item.Directory) RangeStream.CheckAvailable(item.Address);
            return item.Directory ? FileAttributes.Directory : FileAttributes.Normal;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Xml.XmlException
            or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            throw new IOException("네트워크 항목을 확인할 수 없습니다.",e);
        }
    }

    internal SourceItem ResolveDlna(string key)
    {
        var item = Lookup(key) ?? throw new FileNotFoundException("저장된 네트워크 항목이 없습니다.");
        string parent = Path.GetDirectoryName(key)!;
        var folder = Lookup(parent);
        if (item.Service == null && folder?.Service == null) return item;
        if (item.ObjectId != null)
        {
            try
            {
                var response = DlnaDirectory.Browse(item, metadata: true).GetAwaiter().GetResult();
                var current = response.FirstOrDefault(n => n.ObjectId == item.ObjectId && n.Directory == item.Directory);
                if (current != null) return Store(parent, [current])[0].Value;
            }
            catch (Exception ex) when (ex is HttpRequestException { StatusCode: not null } or InvalidDataException)
            {
                // Some servers implement BrowseDirectChildren only.
            }
        }
        if (folder?.Service != null)
        {
            var children = DlnaDirectory.Browse(folder).GetAwaiter().GetResult();
            var found = Store(parent, children, fullListing: true).FirstOrDefault(p => p.Key == key);
            return found.Value ?? throw new FileNotFoundException("서버에서 항목을 찾을 수 없습니다.");
        }
        if (item.Directory) _ = DlnaDirectory.Browse(item).GetAwaiter().GetResult();
        return item;
    }
}
