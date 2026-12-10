using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace ParallaxPlayer;

public sealed record Track(string Type, string Id, string Label,bool Supported=true,string Codec="")
{
    public bool External {get;init;}
}
public sealed record MediaState
{
    public int Generation { get; init; }
    public string Path { get; init; } = "";
    public string Status { get; init; } = "Idle";
    public string Error { get; init; } = "";
    public bool Loaded { get; init; }
    public bool Paused { get; init; }
    public bool Ended { get; init; }
    public double Position { get; init; }
    public double Duration { get; init; }
    public double? AudioPts { get; init; }
    public double? VideoPts { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double FrameRate {get;init;}
    public double PackedAspect {get;init;}
    public int Drops { get; init; }
    public int DecoderDrops { get; init; }
    public string Decoder { get; init; } = "";
    public string AudioOutput { get; init; } = "";
    public string AudioDevice { get; init; } = "";
    public Track[] Tracks { get; init; } = [];
    public string Audio { get; init; } = "";
    public double Volume { get; init; } = 100;
    public double Speed { get; init; } = 1;
    public bool Muted { get; init; }
    public string Subtitle { get; init; } = "";
    public string Caption { get; init; } = "";
    public string StereoMetadata { get; init; } = "";
    public int Restart { get; init; }
}

// Only this thread calls blocking control APIs and inspects track lists.
internal sealed unsafe class MediaEngine : IDisposable
{
    internal nint Core { get; }
    readonly ConcurrentQueue<(string name,string value,int generation)> commands = new();
    readonly AutoResetEvent wake = new(false);
    readonly Thread worker;
    volatile MediaState state = new();
    volatile bool stopping;
    long requestedEntry=-1,eventEntry=-1;
    bool refreshInfo=true;
    public MediaState State => state;

    public MediaEngine(bool loop,string? headsetAudio,string? audioDump)
    {
        Core = Mpv.mpv_create();
        if (Core == 0) throw new InvalidOperationException("libmpv initialization failed");
        foreach (var (k,v) in new (string,string)[] {
            ("config","no"), ("load-scripts","no"), ("vo","libmpv"),
#if ANDROID
            ("hwdec","mediacodec-copy,auto-copy"), ("ao","audiotrack,opensles"),
#else
            ("hwdec","d3d11va,d3d11va-copy,auto-copy"),
            ("ao",audioDump==null?"wasapi":"pcm"),
#endif
            ("keep-open","yes"), ("sub-auto","fuzzy"), ("sub-visibility","no"),
            ("osd-level","0"), ("video-timing-offset","0"), ("audio-display","no"),
            ("keepaspect","no"), ("target-trc","srgb"), ("target-prim","bt.709"), ("loop-file",loop ? "inf" : "no") })
            Mpv.Check(Mpv.mpv_set_option_string(Core,k,v));
        if(audioDump!=null)
        {
            if(File.Exists(audioDump))throw new IOException("Audio dump path already exists");
            Mpv.Check(Mpv.mpv_set_option_string(Core,"ao-pcm-file",Path.GetFullPath(audioDump)));
            Mpv.Check(Mpv.mpv_set_option_string(Core,"audio-format","s16"));
        }
        Mpv.Check(Mpv.mpv_initialize(Core));
        Mpv.Check(Mpv.mpv_observe_property(Core,1,"track-list",0));
        foreach(string property in new[]{"dwidth","dheight","hwdec-current","aid","sid","audio-device","current-ao","video-params/stereo-in"})
            Mpv.Check(Mpv.mpv_observe_property(Core,2,property,0));
        if(headsetAudio!=null)
        {
            int n=(int)Mpv.Number(Core,"audio-device-list/count");
            for(int i=0;i<n;i++)
            {
                string id=Mpv.Get(Core,$"audio-device-list/{i}/name");
                if(id.StartsWith("wasapi/",StringComparison.OrdinalIgnoreCase) &&
                    id.Contains(headsetAudio,StringComparison.OrdinalIgnoreCase))
                {
                    Mpv.Check(Mpv.mpv_set_property_string(Core,"audio-device",id));
                    break;
                }
            }
        }
        worker = new Thread(Run) { IsBackground = true, Name = "Media controls" };
    }
    public void Start() => worker.Start();
    public void Send(string name, string value, int generation)
    {
        commands.Enqueue((name,value,generation));
        wake.Set();
    }
    void Do(string name,string value,int gen)
    {
        switch (name)
        {
            case "open":
                requestedEntry=-1;
                state = new() { Path=value, Generation=gen, Status="Opening" };
                Mpv.Command(Core,"stop");
                if (!File.Exists(value)) throw new IOException("File could not be found");
                // Hold frame zero while the GPU creates
                // the destination. Start WASAPI after the first scene draw.
                Mpv.Check(Mpv.mpv_set_property_string(Core,"pause","yes"));
#if ANDROID
                Mpv.Command(Core,"loadfile",value,"replace","-1","start="+Mpv.Seconds(HeadsetProfile.Resume(value)));
#else
                Mpv.Command(Core,"loadfile",value,"replace","-1","start=0");
#endif
                // The replace command leaves exactly the entry it inserted.
                // START_FILE carries this ID even on same-path retries.
                requestedEntry=(long)Mpv.Number(Core,"playlist/0/id",-1);
                break;
            case "close":
                requestedEntry=-1;
                state = new() { Generation=gen };
                Mpv.Command(Core,"stop");
                break;
            case "speed":
                if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var speed)
                    && double.IsFinite(speed))
                    Mpv.Check(Mpv.mpv_set_property_string(Core,"speed",Mpv.Seconds(Math.Clamp(speed,0.25,4))));
                break;
            case "volume":
                if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var volume)
                    && double.IsFinite(volume))
                    Mpv.Check(Mpv.mpv_set_property_string(Core,"volume",Mpv.Seconds(Math.Clamp(volume,0,100))));
                break;
            case "mute":
                Mpv.Command(Core,"cycle","mute");
                break;
            case "pause": case "play": case "toggle":
                if (!state.Loaded) return;
                bool play = name == "play" || (name == "toggle" && (state.Paused || state.Ended));
                if (play && state.Ended) Mpv.Command(Core,"seek","0","absolute+exact");
                Mpv.Check(Mpv.mpv_set_property_string(Core,"pause",play ? "no" : "yes"));
                break;
            case "seek": case "skip":
                if (state.Loaded)
                {
                    Mpv.Check(Mpv.mpv_set_property_string(Core,"pause","yes"));
                    Mpv.Command(Core,"seek",value,name=="seek" ? "absolute+exact" : "relative+exact");
                }
                break;
            case "audio": case "subtitle":
                if (state.Loaded)
                {
                    string type=name=="audio"?"audio":"sub";
                    if(!(value=="no" && type=="sub"))
                    {
                        var track=state.Tracks.FirstOrDefault(t=>t.Id==value && t.Type==type);
                        if(track==null || !track.Supported)throw new ArgumentException(track?.Label??"Unknown track ID");
                    }
                    Mpv.Check(Mpv.mpv_set_property_string(Core,name=="audio" ? "aid" : "sid",value));
                    state=state with {Error=""};
                }
                break;
        }
    }
    Track[] ReadTracks()
    {
        var list = new List<Track>();
        int count=(int)Mpv.Number(Core,"track-list/count");
        for (int i=0; i<count; i++)
        {
            string Get(string k) => Mpv.Get(Core,$"track-list/{i}/{k}");
            string type=Get("type"), id=Get("id"), lang=Get("lang"), title=Get("title");
            if (type is "audio" or "sub")
            {
                string codec=Get("codec");
                bool bitmap=type=="sub" && codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "xsub" or "dvb_teletext" or "hdmv_text_subtitle";
                string format=bitmap?$"{codec} (unsupported image subtitle)":type=="sub" && codec is "ass" or "ssa" ? "ASS plain text" : "";
                list.Add(new Track(type,id,string.Join(" · ",new[]{id,lang,title,format}.Where(s=>s.Length>0)),!bitmap,codec)
                    {External=Get("external")=="yes"});
            }
        }
        return list.ToArray();
    }
    void Poll()
    {
        // Resolve rapid replacements against mpv's active playlist entry.
        while (true)
        {
            var e = *Mpv.mpv_wait_event(Core,0);
            if (e.Id == 0) break;
            if(e.Id==6)eventEntry=Marshal.ReadInt64(e.Data);
            if (e.Id == 8 && requestedEntry>=0 && eventEntry==requestedEntry)
            {
#if ANDROID
                foreach(var caption in HeadsetSources.Captions(state.Path))
                {
                    try { Mpv.Command(Core,"sub-add",caption.Address,"auto",caption.Name); }
                    catch(InvalidOperationException ex) { global::Android.Util.Log.Warn("Parallax",ex.Message); }
                }
#endif
                state = state with { Loaded=true, Error="", Tracks=ReadTracks(), Status="Playing" };
                if(state.Tracks.Any(t=>t.Type=="sub" && !t.Supported && t.Id==Mpv.Get(Core,"sid")))
                    Mpv.mpv_set_property_string(Core,"sid","no");
                refreshInfo=true;
            }
            if (e.Id == 7 && Marshal.ReadInt32(e.Data)==4 && Marshal.ReadInt64(e.Data,8)==requestedEntry)
                state = state with { Loaded=false, Status="Error", Error=Mpv.Error(Marshal.ReadInt32(e.Data,4)) };
            if (e.Id == 21 && eventEntry==requestedEntry) state = state with { Restart=state.Restart+1 };
            if(e.Id==22 && state.Loaded && e.Tag==1) state=state with {Tracks=ReadTracks()};
            if(e.Id==22 && e.Tag==2) refreshInfo=true;
        }
        if (!state.Loaded) return;
        if(refreshInfo)
        {
            int w=(int)Mpv.Number(Core,"video-out-params/w"), h=(int)Mpv.Number(Core,"video-out-params/h");
            double dw=Mpv.Number(Core,"dwidth"),dh=Mpv.Number(Core,"dheight");
            if((int)Mpv.Number(Core,"video-params/rotate")%180!=0)(w,h)=(h,w);
            string stereo=Mpv.Get(Core,"video-params/stereo-in");
            double aspect=dh>0?dw/dh:0;
            // mpv's display aspect already unpacks container-tagged stereo.
            // Store the packed raster aspect so a manual override works too.
            if(stereo is "ab2r" or "ab2l")aspect/=2;
            if(stereo is "sbs2r" or "sbs2l")aspect*=2;
            state=state with {
                Width=w>0?w:(int)dw, Height=h>0?h:(int)dh,PackedAspect=aspect,FrameRate=Mpv.Number(Core,"container-fps"),
                Decoder=Mpv.Get(Core,"hwdec-current"), AudioOutput=Mpv.Get(Core,"current-ao"),AudioDevice=Mpv.Get(Core,"audio-device"),
                Audio=Mpv.Get(Core,"aid"),Subtitle=Mpv.Get(Core,"sid"),StereoMetadata=stereo};
            refreshInfo=false;
        }
        double? Clock(string key) { double n=Mpv.Number(Core,key,double.NaN); return double.IsFinite(n)?n:null; }
        bool paused=Mpv.Get(Core,"pause")=="yes", ended=Mpv.Get(Core,"eof-reached")=="yes";
        double position=Mpv.Number(Core,"time-pos"),duration=Mpv.Number(Core,"duration");
        if(ended && duration>0 && duration-position>Math.Max(1,duration*.01))
        {
            Mpv.Command(Core,"stop");
            state=state with { Loaded=false,Ended=true,Status="Error",Position=position,Duration=duration,
                Error=$"Media ended at {position:F2}s of its declared {duration:F2}s. Retry or open another file." };
            return;
        }
        state = state with {
            Position=position, Duration=duration, Paused=paused, Ended=ended,
            Status=ended?"Ended":paused?"Paused":"Playing", AudioPts=Clock("audio-pts"),
            Drops=(int)Mpv.Number(Core,"frame-drop-count"), DecoderDrops=(int)Mpv.Number(Core,"decoder-frame-drop-count"),
            Volume=Mpv.Number(Core,"volume",100), Muted=Mpv.Get(Core,"mute")=="yes", Speed=Mpv.Number(Core,"speed",1),
            Caption=Mpv.Get(Core,"sub-text")
        };
    }
    void Run()
    {
        while (!stopping)
        {
            try
            {
                while (commands.TryDequeue(out var c)) { Do(c.name,c.value,c.generation); Poll(); }
                Poll();
            }
            catch (Exception e) { state=state with { Error=e.Message, Status=state.Loaded?state.Status:"Error" }; }
            wake.WaitOne(12);
        }
    }
    public void Stop() { stopping=true; wake.Set(); if(worker.IsAlive) worker.Join(); }
    public void Dispose() { Stop(); Mpv.mpv_terminate_destroy(Core); wake.Dispose(); }
}
