using static ParallaxPlayer.PanelType;

namespace ParallaxPlayer;

internal sealed partial class Panel
{
    sealed record Crumb(string Name, string Path, int Width);
    string? breadcrumbPath;
    Crumb[] breadcrumb = [];

    int DrawLocation(string path, int x, int top, int width, Action<string> navigate, Action goToParent)
    {
        if (path.Length == 0)
        {
            surface.Text("드라이브", x, top + 18, width, Small);
            return x + 120;
        }
        if (breadcrumbPath != path)
        {
            var ancestors = new Stack<Crumb>();
            for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            {
                string label = dir.Parent is null ? dir.FullName.Replace('\\', '/') : dir.Name;
                ancestors.Push(new(label, dir.FullName, surface.TextWidth(label, Small) + 16));
            }
            breadcrumb = ancestors.ToArray();
            breadcrumbPath = path;
        }
        const int arrow = 25, ellipsis = 46, height = 36;
        int leaf = breadcrumb.Length - 1;
        int first = leaf;
        int desired = Math.Min(breadcrumb[leaf].Width, width);
        while (first > 0 && leaf-first < 2 && desired + arrow + breadcrumb[first - 1].Width +
            (first > 1 ? ellipsis + arrow : 0) <= width)
        {
            desired += arrow + breadcrumb[--first].Width;
        }
        if (first > 0)
        {
            surface.PathLink("path-more", "…", x, top, ellipsis, height, goToParent);
            surface.Text("›", x + ellipsis, top + height / 2, arrow, Small, center: true);
            x += ellipsis + arrow;
            width -= ellipsis + arrow;
        }
        for (int i = first; i <= leaf; i++)
        {
            var crumb = breadcrumb[i];
            int size = Math.Min(width, crumb.Width);
            surface.PathLink($"ancestor-{leaf - i}", crumb.Name, x, top, size, height,
                i == leaf ? null : () => navigate(crumb.Path));
            if (i == leaf) return x + size;
            surface.Text("›", x + size, top + height / 2, arrow, Small, center: true);
            x += size + arrow;
            width -= size + arrow;
        }
        return x;
    }
}
