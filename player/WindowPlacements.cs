namespace ParallaxPlayer;

internal sealed record ResetOptions(bool Recenter = false, bool Visibility = false, bool Startup = false);

internal sealed class WindowPlacements
{
    readonly LibraryProfileFile<Dictionary<string, WindowRect>> file;
    Dictionary<string, WindowRect> values = new();

    readonly LibraryProfileFile<ResetOptions> optionsFile;
    internal ResetOptions Options { get; private set; } = new();
    internal int PanelRevision { get; private set; }
    internal int FlatRevision { get; private set; }

    internal WindowPlacements(string profile)
    {
        optionsFile = new(Path.Combine(profile, "vr-window-reset.json"), () => new());
        try { Options = optionsFile.Read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { StereoKit.Log.Warn(e.Message); }
        file = new(Path.Combine(profile, "vr-windows.json"), () => new());
        try { values = file.Read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { StereoKit.Log.Warn(e.Message); }
        if (Options.Startup) ResetGroup(includeFlat: true);
    }

    internal void ChangeOptions(Func<ResetOptions, ResetOptions> change)
    {
        try { Options = optionsFile.Update(change); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { StereoKit.Log.Warn(e.Message); }
    }

    internal void ResetGroup(bool includeFlat)
    {
        PanelRevision++;
        if (includeFlat) FlatRevision++;
        Remove(key => includeFlat || key is not ("flat" or "move-flat"));
    }

    internal void PanelsToggled()
    {
        if (Options.Visibility) ResetGroup(includeFlat: false);
    }

    internal void ResetWindow(string sizeKey, string moveKey) =>
        Remove(key => key == sizeKey || key == moveKey || moveKey == "move-explorer" && key is "folder" or "gallery");

    void Remove(Func<string, bool> matches)
    {
        try
        {
            values = file.Update(all =>
            {
                foreach (var key in all.Keys.Where(matches).ToArray()) all.Remove(key);
                return all;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { StereoKit.Log.Warn(e.Message); }
    }

    internal WindowRect Get(string key) => values.GetValueOrDefault(key);

    internal void Save(string key, WindowRect adjustment)
    {
        values[key] = adjustment;
        try { values = file.Update(all => { all[key] = adjustment; return all; }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { StereoKit.Log.Warn(e.Message); }
    }
}
