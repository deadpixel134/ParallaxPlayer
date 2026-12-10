using System.Globalization;
using System.Text.Json;
using Android.Content;

namespace ParallaxPlayer;

internal static class HeadsetProfile
{
    static ISharedPreferences preferences = null!;
    static int lastGeneration = -1;
    static long nextCheckpoint;

    internal static void Initialize(MainActivity activity, string profile)
    {
        preferences = activity.GetPreferences(FileCreationMode.Private)!;
        lastGeneration = -1;
        if (preferences.GetBoolean("shared-profile-imported",false)) return;
        using (var history = new LibraryHistory(profile))
        {
            var lists = new PlaylistStore(profile);
            foreach (var key in preferences.All!.Keys.Where(k => k.StartsWith("queue/")))
            {
                bool favorite = key=="queue/favorites";
                try
                {
                    var entries = JsonSerializer.Deserialize<string[][]>(preferences.GetString(key,"[]")!) ?? [];
                    var paths = entries.Where(e=>e.Length>=2)
                        .Select(e=>HeadsetSources.Import(e[0],e[1],favorite)).OfType<string>().ToArray();
                    if (favorite) {
                        foreach (var p in paths.Reverse()) if(!history.IsFavoriteFolder(p)) history.ToggleFavoriteFolder(p);
                    } else if (key=="queue/recent") {
                        foreach (var p in paths.Reverse()) history.RememberFile(p);
                    } else if (key.StartsWith("queue/named/") && !lists.Saved.Contains(key[12..],StringComparer.OrdinalIgnoreCase)) {
                        lists.Clear();lists.Add(paths);lists.SaveAs(key[12..]);
                    }
                }
                catch(Exception ex) when(ex is JsonException or ArgumentException) { Android.Util.Log.Warn("Parallax",ex.Message); }
            }
            var view=Path.Combine(activity.FilesDir!.AbsolutePath,"view");
            if(File.Exists(view)){
                var fields=File.ReadAllText(view).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(fields.Length>=11){
                    if(fields[3]=="0") File.WriteAllText(Path.Combine(profile,"comfort.disabled"),"");
                    if(fields[4]=="0") File.WriteAllText(Path.Combine(profile,"vr-tutorial.json"),"{\"Finished\":true}");
                    if(float.TryParse(fields[9],CultureInfo.InvariantCulture,out float strength)) history.SetComfortStrength(Math.Clamp((int)Math.Round(strength*100),10,100));
                    if(float.TryParse(fields[10],CultureInfo.InvariantCulture,out float speed)) history.SetComfortSensitivity(speed<.4f?0:speed<.75f?1:2);
                }
            }
            if(File.Exists(view+".controls") && !File.Exists(Path.Combine(profile,"controller-bindings.json"))){
                var values=File.ReadAllText(view+".controls").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(values.Length==37 && int.TryParse(values[0],out int seconds) && ControllerBindings.Intervals.Contains(seconds)){
                    var layouts=new ControllerBindings.Layouts{SeekSeconds=seconds};
                    for(int i=0;i<36;i++){
                        if(!int.TryParse(values[1+i],out int v) || !Enum.IsDefined((ControlAction)v)) continue;
                        var action=v switch {3=>ControlAction.CommonBackward,4=>ControlAction.CommonForward,16=>ControlAction.Backward,17=>ControlAction.Forward,_=>(ControlAction)v};
                        layouts.For(i>=18)[((ControlInput)(i%18)).ToString()]=action.ToString();
                    }
                    new LibraryProfileFile<ControllerBindings.Layouts>(Path.Combine(profile,"controller-bindings.json"),()=>new()).Update(_=>layouts);
                }
            }
        }
        preferences.Edit()!.PutBoolean("shared-profile-imported",true)!.Apply();
    }
    static string Key(string path) => HeadsetSources.ProfileKey(path) ?? new Java.IO.File(path).ToURI()!.ToASCIIString()!;
    static string ReadKey(string setting,string path){
        string key=setting+Key(path);
        return !preferences.Contains(key) && HeadsetSources.LegacyAddress(path) is string old ? setting+old : key;
    }
    internal static double Resume(string path) => Math.Max(0,preferences.GetLong(ReadKey("resume/",path),0))/1000.0;
    internal static int Format(string path) => preferences.GetInt(ReadKey("format/",path),-1);
    internal static void SaveFormat(string path,Projection view,Packing packing,bool swap)
    {
        if(path.Length>0) preferences.Edit()!.PutInt("format/"+Key(path),(int)view+8*(int)packing+(swap?32:0))!.Apply();
    }
    internal static void Checkpoint(MediaState media, bool force=false)
    {
        if(!media.Loaded || media.Duration<=0 || media.Path.Length==0) return;
        long now=Environment.TickCount64;
        if(!force && media.Generation==lastGeneration && now<nextCheckpoint)return;
        nextCheckpoint=now+5000;lastGeneration=media.Generation;
        long ms=media.Ended || media.Position>media.Duration-5 ? 0 : (long)(media.Position*1000);
        preferences.Edit()!.PutLong("resume/"+Key(media.Path),ms)!.Apply();
    }
}
