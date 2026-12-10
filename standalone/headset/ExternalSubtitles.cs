namespace ParallaxPlayer;

internal static class ExternalSubtitles
{
    // Default sub-auto-exts in the bundled mpv 0.42.
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) {
        ".ass", ".idx", ".lrc", ".mks", ".pgs", ".rt", ".sbv", ".scc", ".smi", ".srt",
        ".srv3", ".ssa", ".sub", ".sup", ".utf", ".utf-8", ".utf8", ".vtt", ".ytt"
    };

    internal static bool IsSubtitle(string name) => Extensions.Contains(Path.GetExtension(name));

    internal static SourceCaption[] ForVideo(string video, IReadOnlyList<SourceCaption> subtitles)
    {
        var stem = Path.GetFileNameWithoutExtension(video).Trim();
        var matches = subtitles.Where(sub => IsSubtitle(sub.Name) &&
            Path.GetFileNameWithoutExtension(sub.Name).Contains(stem, StringComparison.OrdinalIgnoreCase)).ToArray();
        var indexed = matches.Where(sub => Path.GetExtension(sub.Name).Equals(".idx", StringComparison.OrdinalIgnoreCase))
            .Select(sub => Path.GetFileNameWithoutExtension(sub.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dataFiles = matches.Where(sub => Path.GetExtension(sub.Name).Equals(".sub",StringComparison.OrdinalIgnoreCase))
            .ToLookup(sub => Path.GetFileNameWithoutExtension(sub.Name), StringComparer.OrdinalIgnoreCase);
        return matches.Where(sub => !Path.GetExtension(sub.Name).Equals(".sub", StringComparison.OrdinalIgnoreCase) ||
            !indexed.Contains(Path.GetFileNameWithoutExtension(sub.Name)))
            .Select(sub => Path.GetExtension(sub.Name).Equals(".idx",StringComparison.OrdinalIgnoreCase)
                ? sub with { CompanionAddress = dataFiles[Path.GetFileNameWithoutExtension(sub.Name)].FirstOrDefault()?.Address } : sub)
            .OrderByDescending(sub => Path.GetFileNameWithoutExtension(sub.Name).Equals(stem,StringComparison.OrdinalIgnoreCase))
            .ThenBy(sub => sub.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
