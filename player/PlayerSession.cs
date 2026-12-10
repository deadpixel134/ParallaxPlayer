using System.Diagnostics;
using System.Globalization;
using StereoKit;

namespace ParallaxPlayer;

public enum Projection { Flat, VR180, VR360, Fisheye, Fisheye360 }
public enum Packing { Mono, SBS, TB }
public sealed record PlayerState(MediaState Media, Projection Projection, Packing Layout, bool Swap,
    bool PanelVisible, Pose Anchor, bool ComfortEnabled)
{
    public float FisheyeFov {get;init;}=180;
    public string FormatStatus {get;init;}="Idle";
    public bool EyeOrderUncertain {get;init;}
    public float CaptionDistance {get;init;}=.75f;
    public EyeOffset PresentedOffset {get;init;}
    public bool ComfortApplied=>PresentedOffset.Left!=0 || PresentedOffset.Right!=0;
    public bool ComfortCapable {get;init;}
    public int ComfortStrength {get;init;}=LibraryHistory.DefaultComfortStrength;
    public int ComfortSensitivity {get;init;}
    public bool ComfortPreferred {get;init;}
    public string ComfortStatus {get;init;}="Off";
    public string? ComfortReason {get;init;}
}

public sealed class PlayerSession : IDisposable
{
    readonly MediaEngine engine;
    readonly VideoTexture surface;
#if DEBUG
    internal Matrix FlatProbeTransform => scene.DisplayTransform(State, surface.Texture!);
#endif
    internal PanelInput MaskFlat(PanelInput input) => surface.Texture is {} movie ? scene.MaskFlat(State, movie, input) : input;
    internal int FlatMoveSource => scene.FlatMoveSource;
    internal bool FlatCaptured => scene.FlatCaptured;
    internal bool ResizeFlat(PanelInput input, bool rightClick, bool leftClick) =>
        surface.Texture is {} movie && scene.ResizeFlat(State, movie, input, rightClick, leftClick);

    readonly MovieScene scene;
    internal WindowPlacements Placements { get; }
    readonly Action<string,object> log;
    readonly IPlayerComfort? comfort;
#if !ANDROID
    readonly FixtureMarker? marker;
#endif
    readonly QueuePlayback queue;
    (QueuePlayback.Request Request, CancellationTokenSource Cancellation, Task<QueuePlayback.Probe> Task)? queueProbe;
    IReadOnlyList<PlaylistEntry>? handledQueueEnd;
    bool suppressQueueEnd;
    bool openingQueueEntry;
    int generation, first = -1, lastRestart, pendingRestart;
    bool panel=true, hasFrame, manualLayout, startPlaying;
    readonly string comfortOffFile;
    bool comfortPreferred;
    string file="";
    double? target;
    long startTime, seekTime, waitingForFirstSince;
    long seekRenderCount;
    bool resumeAfterSeek;
    (long Start,int Generation,double Position)? firstQueued;
    (long Start,int Generation,double Target,double Position)? seekQueued;
    Projection projection;
    Packing layout;
    bool swap, eyeOrderKnown;
    Pose anchor = Pose.Identity;
    internal int OriginRevision { get; private set; }
    Task<string?>? adjacentFile;
    EyeOffset displayedOffset;
    EyeOffset presentedOffset;
    float captionDistance=.75f;
    float fisheyeFov=180;
    FormatHint formatHint;
    string formatStatus="Idle";
    bool probeStarted;
    CancellationTokenSource? probeCancel;
    Task<FormatDecision>? probeTask;
    readonly int? formatSeed;
    readonly int formatTimeoutMs;
    public bool CanRetryVR {get;internal set;}
    internal bool RestartVRRequested {get;private set;}
    internal string CurrentFile=>file;
    internal bool Seeking=>target.HasValue;
    internal LibraryHistory History { get; }
    public MediaLibrary Library { get; }
    public Guid? CurrentQueueId => queue.CurrentId;
    public string? QueuePlaybackError { get; private set; }
    bool Eligible => file.Length>0 && projection==Projection.VR180 && layout!=Packing.Mono;
    bool ComfortOn => comfortPreferred && Eligible && ComfortAvailable;
    public PlayerState State => Snapshot(engine.State);
    PlayerState Snapshot(MediaState media) => new(media,projection,layout,swap,panel,anchor,ComfortOn) {
        FisheyeFov=fisheyeFov,FormatStatus=formatStatus,EyeOrderUncertain=layout!=Packing.Mono && !eyeOrderKnown,CaptionDistance=captionDistance,PresentedOffset=presentedOffset,
        ComfortStrength=History.ComfortStrength,ComfortSensitivity=History.ComfortSensitivity,
        ComfortCapable=ComfortAvailable && Eligible,ComfortPreferred=comfortPreferred,
        ComfortReason=ComfortOn ? comfort?.Reason : null,
        ComfortStatus=!ComfortAvailable?"Unavailable":!Eligible?"Incompatible":!comfortPreferred?"Off":comfort!.Status
    };
    internal ControllerBindings Bindings { get; }
    public bool ComfortAvailable => comfort != null && comfort.Status!="Unavailable";

    internal PlayerSession(string profile,bool loop,Action<string,object> log,IPlayerComfort? estimator=null,bool markers=false,string? audioDump=null,int? formatSeed=null,int formatTimeoutMs=8000)
    {
        Placements = new(profile);
        scene = new(Placements);
        this.log=log;
        this.formatSeed=formatSeed;
        this.formatTimeoutMs=formatTimeoutMs;
        comfortOffFile=Path.Combine(profile,"comfort.disabled");
        comfortPreferred=!File.Exists(comfortOffFile);
        Bindings = new(profile);
        History = new LibraryHistory(profile);
#if ANDROID
        engine=new(loop,null,audioDump);
#else
        engine=new(loop,HeadsetAudio(),audioDump);
#endif
        try { surface=new(engine.Core); }
        catch { engine.Dispose(); throw; }
        Library=new MediaLibrary(profile);
        queue=new QueuePlayback(Library.Playlists);
        comfort=estimator;
#if !ANDROID
        if(markers)marker=new(log);
#endif
        engine.Start();
    }
    static unsafe string? HeadsetAudio()
    {
        if(Backend.XRType!=BackendXRType.OpenXR || !Backend.OpenXR.ExtEnabled("XR_OCULUS_audio_device_guid"))return null;
        var get=(delegate* unmanaged<ulong,char*,int>)Backend.OpenXR.GetFunctionPtr("xrGetAudioOutputDeviceGuidOculus");
        if(get==null)return null;
        char* buffer=stackalloc char[128];
        if(get(Backend.OpenXR.Instance,buffer)<0)return null;
        return Guid.TryParse(new string(buffer),out var guid)?guid.ToString("D"):null;
    }
    internal void SetPanelVisible(bool visible, bool userAction)
    {
        if (panel != visible && userAction) Placements.PanelsToggled();
        panel = visible;
    }

    internal bool Recenter()
    {
        if (Backend.XRType == BackendXRType.OpenXR && !World.Tracked.IsActive()) return false;
        var head = Input.Head;
        var q = head.orientation;
        if (!float.IsFinite(head.position.x + head.position.y + head.position.z) ||
            !float.IsFinite(q.x + q.y + q.z + q.w) || q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w < .5f)
            return false;
        anchor = new(head.position, q.Normalized);
        OriginRevision++;
        log("view-origin", new { position = anchor.position.ToString(), forward = anchor.Forward.ToString(), up = anchor.Up.ToString() });
        return true;
    }
    internal static (Projection,Packing,bool) Detect(string path)
    {
        var hint=FormatHint.FromFilename(path);
        return (hint.View??Projection.Flat,hint.Layout??Packing.Mono,hint.Swap??false);
    }
    void FinishProbe(string status)
    {
        if(probeCancel!=null)
        {
            var source=probeCancel;
            source.Cancel();
            if(probeTask!=null)_=probeTask.ContinueWith(_=>source.Dispose(),TaskScheduler.Default);
            else source.Dispose();
        }
        probeTask=null;probeCancel=null;probeStarted=true;formatStatus=status;
    }
    void ApplyFilename(FormatHint hint)
    {
        formatHint=hint;
        projection=hint.View??Projection.Flat; layout=hint.Layout??Packing.Mono;
        swap=hint.Swap??false; eyeOrderKnown=hint.Swap.HasValue;
        fisheyeFov=hint.Fov; probeStarted=hint.Complete;
    }
#if ANDROID
    bool refreshNetworkHint;
#endif
    void CheckFormat(MediaState m)
    {
#if ANDROID
        if(refreshNetworkHint)
        {
            refreshNetworkHint=false;
            if(!manualLayout && formatStatus!="Manual") ApplyFilename(FormatHint.FromFilename(file));
        }
#endif
        if(!manualLayout && formatStatus!="Manual" && (formatHint.Complete || !probeStarted || probeTask!=null))
        {
            var hint=formatHint.WithStereoMetadata(m.StereoMetadata);
            if(hint!=formatHint && (layout!=hint.Layout || !eyeOrderKnown || swap!=hint.Swap))
            {
                if(layout!=hint.Layout || swap!=(hint.Swap??false))ClearComparison();
                layout=hint.Layout??layout;swap=hint.Swap??swap;eyeOrderKnown=hint.Swap.HasValue;
                if(formatStatus=="Filename")formatStatus="Metadata";
            }
        }
        if(probeTask is {IsCompleted:true} task)
        {
            probeTask=null;probeCancel?.Dispose();probeCancel=null;
            try
            {
                var result=task.GetAwaiter().GetResult();
                var nextView=result.View??projection;
                var nextLayout=result.Layout??layout;
                bool nextSwap=result.Swap??swap;
                if(nextView!=projection || nextLayout!=layout || swap!=nextSwap)ClearComparison();
                swap=nextSwap;eyeOrderKnown=result.Swap.HasValue || nextLayout==layout && eyeOrderKnown;
                projection=nextView;layout=nextLayout;
                formatStatus=result.Evidence switch {"container"=>"Metadata","unsupported projection"=>"Unsupported","uncertain"=>"Uncertain",_=>result.Decided?"Image":"Uncertain"};
                log("format-selected",new {generation,projection=projection.ToString(),layout=layout.ToString(),swap,formatStatus,result.Evidence});
            }
            catch(Exception e) when(e is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {formatStatus="Unavailable";log("format-unavailable",new {generation,e.Message});}
        }
        if(probeStarted || !hasFrame || firstQueued.HasValue || m.Duration<=0 || m.Width<=0 || m.Height<=0)return;
        probeStarted=true;formatStatus="Inspecting";
        log("format-probe-start",new {generation});
        var token=(probeCancel=new()).Token;
        string path=file;var snapshot=formatHint;
        var random=formatSeed.HasValue?new Random(formatSeed.Value):Random.Shared;
        probeTask=Task.Run(()=>FormatProbe.Inspect(path,m,snapshot,random,log,token,formatTimeoutMs),token);
    }
    void ClearComparison()
    {
        displayedOffset=default;
        comfort?.Reset();
    }
    void SetComfort(bool enabled)
    {
        comfortPreferred=enabled;
        ClearComparison();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(comfortOffFile)!);
            if (enabled) File.Delete(comfortOffFile);
            else
            {
                using var marker = File.Open(comfortOffFile,FileMode.OpenOrCreate,FileAccess.Write,FileShare.ReadWrite);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("comfort-preference-save-error",new {ex.Message});
        }
    }
    public bool PlayQueue(Guid? startId = null) => BeginQueueProbe(new(startId, 0));
    public bool PlayNext() => BeginQueueProbe(new(null, 1));
    public bool PlayPrevious() => BeginQueueProbe(new(null, -1));

    bool BeginQueueProbe(QueuePlayback.Request request)
    {
        var cancellation = new CancellationTokenSource();
        var task = queue.ProbeAsync(request, cancellation.Token);
        if (task is null)
        {
            cancellation.Dispose();
            return false;
        }
        CancelQueueProbe();
        QueuePlaybackError = null;
        queueProbe = (request, cancellation, task);
        return true;
    }

    void CancelQueueProbe()
    {
        if (queueProbe is not { } pending) return;
        queueProbe = null;
        pending.Cancellation.Cancel();
        pending.Cancellation.Dispose();
    }

    void SuppressQueueEnd()
    {
        suppressQueueEnd = true;
        if (queueProbe is { Request.Automatic: true }) CancelQueueProbe();
    }

    bool UpdateQueueProbe(bool ended)
    {
        if (!ended)
        {
            handledQueueEnd = null;
            suppressQueueEnd = false;
            if (queueProbe is { Request.Automatic: true }) CancelQueueProbe();
        }
        if (queueProbe is { Task.IsCompletedSuccessfully: true } pending)
        {
            var result = pending.Task.Result;
            CancelQueueProbe();
            if (!queue.IsCurrent(result))
            {
                if (BeginQueueProbe(pending.Request)) return false;
            }
            else
            {
                if (result.Missing + result.Inaccessible > 0)
                    log("queue-skipped", new {generation, result.Missing, result.Inaccessible});
                if (OpenQueueEntry(queue.Apply(result))) return true;
                QueuePlaybackError = result.Inaccessible > 0
                    ? "Unable to access one or more queue items."
                    : result.Missing > 0 ? "The remaining queue items are missing." : null;
                if (pending.Request.Automatic)
                {
                    handledQueueEnd = result.Entries;
                    log("queue-end", new {generation});
                }
            }
        }
        if (ended && !suppressQueueEnd && queueProbe is null && queue.CurrentId is not null
            && !ReferenceEquals(handledQueueEnd, Library.Playlists.Current))
            BeginQueueProbe(new(null, 1, Automatic: true));
        return false;
    }

    bool OpenQueueEntry(PlaylistEntry? entry)
    {
        if (entry is null) return false;
        openingQueueEntry = true;
        try { Execute("open", entry.Path); }
        finally { openingQueueEntry = false; }
        return true;
    }

    public void Execute(string command,string? argument=null)
    {
        command=command.Trim().ToLowerInvariant();
        string arg=argument?.Trim() ?? "";
        log("command",new {command,argument=arg});
        switch (command)
        {
            case "restart-vr":
                if(CanRetryVR){RestartVRRequested=true;SK.Quit();}
                return;
            case "retry":
                if (file.Length > 0)
                {
                    if (queue.CurrentId is Guid queued) OpenQueueEntry(new(queued, file));
                    else Execute("open", file);
                }
                return;
            case "next-file": case "previous-file":
                int direction = command == "next-file" ? 1 : -1;
                if (queue.CurrentId.HasValue) BeginQueueProbe(new(null, direction));
                else if (file.Length > 0) adjacentFile = Library.AdjacentFileAsync(file, direction);
                return;
            case "queue-add": if (arg.Length > 0) Library.Playlists.Add([arg]); return;
            case "queue-play": PlayQueue(); return;
            case "queue-next": PlayNext(); return;
            case "queue-previous": PlayPrevious(); return;
            case "open":
                adjacentFile = null;
#if ANDROID
                HeadsetProfile.Checkpoint(engine.State,true);
#endif
                try { file=Path.GetFullPath(arg); }
                catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException)
                { log("invalid-command",new {command,error=ex.Message});return; }
                if (!openingQueueEntry) queue.Stop();
                CancelQueueProbe();
                handledQueueEnd = null;
                suppressQueueEnd = false;
                QueuePlaybackError = null;
                generation++; startTime=Stopwatch.GetTimestamp();
                FinishProbe("Filename");
                ApplyFilename(FormatHint.FromFilename(file));
                manualLayout=false;hasFrame=false;waitingForFirstSince=0;
#if ANDROID
                refreshNetworkHint=HeadsetSources.IsNetwork(file);
#endif
                log("format-filename",new {generation,view=formatHint.View?.ToString(),layout=formatHint.Layout?.ToString(),swap,fisheyeFov,complete=formatHint.Complete});
#if ANDROID
                int saved=HeadsetProfile.Format(file);
                if(saved>=0 && Enum.IsDefined((Projection)(saved&7)) && Enum.IsDefined((Packing)((saved>>3)&3))){
                    projection=(Projection)(saved&7);layout=(Packing)((saved>>3)&3);swap=(saved&32)!=0;
                    eyeOrderKnown=true;manualLayout=true;FinishProbe("Manual");
                }
#endif
                first=-1; target=null; panel=true; startPlaying=true; ClearComparison();
                engine.Send("open",file,generation); return;
            case "close":
#if ANDROID
                HeadsetProfile.Checkpoint(engine.State,true);
#endif
                adjacentFile = null;
                queue.Stop();
                CancelQueueProbe();
                handledQueueEnd = null;
                suppressQueueEnd = false;
                QueuePlaybackError = null;
                FinishProbe("Idle");
                generation++; file=""; target=null; panel=true; hasFrame=false; ClearComparison();
                engine.Send("close","",generation); return;
            case "play": case "toggle": case "pause":
                if(first!=generation && file.Length>0)
                {
                    startPlaying=command=="toggle"?!startPlaying:command=="play";
                    return;
                }
                if(target.HasValue)
                {
                    resumeAfterSeek=command=="toggle"?!resumeAfterSeek:command=="play";
                    return;
                }
                if (command=="play" || command=="toggle" && (engine.State.Paused || engine.State.Ended))
                {
                    if (engine.State.Ended) SuppressQueueEnd();
                    SetPanelVisible(false, userAction: true);
                }
                engine.Send(command,"",generation); return;
            case "seek": case "skip":
                if (!double.TryParse(arg,NumberStyles.Float,CultureInfo.InvariantCulture,out double pos) || !double.IsFinite(pos)) return;
                var m=engine.State;
                if (!m.Loaded) return;
                if (m.Ended) SuppressQueueEnd();
                if(!target.HasValue)resumeAfterSeek=!m.Paused;
                target=Math.Clamp(command=="skip"?(target??m.Position)+pos:pos,0,m.Duration);
                pendingRestart=m.Restart; seekTime=Stopwatch.GetTimestamp(); comfort?.Reset();
                seekRenderCount=surface.Frames+surface.Redraws;
                engine.Send("seek",Mpv.Seconds(target.Value),generation); return;
            case "audio": case "subtitle": case "volume": case "mute": case "speed": engine.Send(command,arg,generation); return;
            case "fov":
                if(float.TryParse(arg,CultureInfo.InvariantCulture,out var fov) && float.IsFinite(fov) && fov is >=90 and <=240)
                    fisheyeFov=fov;
                return;
            case "caption-distance":
                if(float.TryParse(arg,CultureInfo.InvariantCulture,out float meters) && float.IsFinite(meters))captionDistance=Math.Clamp(meters,.5f,3f);
                return;
            case "projection":
                if(Enum.TryParse<Projection>(arg,true,out var p) && Enum.IsDefined(p)) {
                    FinishProbe("Manual"); if(projection!=p)ClearComparison(); projection=p;
#if ANDROID
                    HeadsetProfile.SaveFormat(file,projection,layout,swap);
#endif
                }
                return;
            case "layout":
                if(Enum.TryParse<Packing>(arg,true,out var l) && Enum.IsDefined(l)) {
                    FinishProbe("Manual");
                    if(layout!=l){ClearComparison();eyeOrderKnown=false;}
                    layout=l;manualLayout=true;
#if ANDROID
                    HeadsetProfile.SaveFormat(file,projection,layout,swap);
#endif
                }
                return;
            case "swap":
                bool nextSwap=arg.Length==0 ? !swap : arg.Equals("on",StringComparison.OrdinalIgnoreCase);
                FinishProbe("Manual"); if(nextSwap!=swap)ClearComparison(); swap=nextSwap;eyeOrderKnown=true;manualLayout=true;
#if ANDROID
                    HeadsetProfile.SaveFormat(file,projection,layout,swap);
#endif
                return;
            case "panel":
                bool visible = arg.Length == 0 ? !panel : arg.Equals("on", StringComparison.OrdinalIgnoreCase);
                SetPanelVisible(visible, userAction: true);
                return;
            case "recenter":
                if (Recenter() && Placements.Options.Recenter) Placements.ResetGroup(includeFlat: true);
                return;
            case "comfort-strength":
                if (int.TryParse(arg,out int strength)) History.SetComfortStrength(strength);
                return;
            case "comfort-sensitivity":
                if (int.TryParse(arg,out int sensitivity)) History.SetComfortSensitivity(sensitivity);
                return;
            case "comfort":
                if (arg.Length==0) SetComfort(!comfortPreferred);
                else if (arg is "on" or "off") SetComfort(arg=="on");
                return;
            default: log("invalid-command",new{command,error="Unknown command"});return;
        }
    }
    internal void Draw(bool shadeVideo)
    {
        if (adjacentFile is { IsCompleted: true } lookup)
        {
            adjacentFile = null;
            if (lookup.GetAwaiter().GetResult() is string next) Execute("open", next);
        }
#if !ANDROID
        marker?.Poll();
#endif
        var m=engine.State;
        bool current=m.Generation==generation && m.Loaded;
        if (UpdateQueueProbe(current && m.Status!="Error" && m.Ended)) return;
        if (!current || m.Status=="Error") { displayedOffset=default; panel=true; return; }
#if ANDROID
        HeadsetProfile.Checkpoint(m);
#endif
        CheckFormat(m);
        bool updated=surface.Update(m.Width,m.Height,!hasFrame);
        if (updated && (surface.LastFlags&6)==0) hasFrame=true;
        if(!hasFrame && m.Paused && m.Restart>0 && m.Width>0 && !target.HasValue)
        {
            // A reopened paused VO can finish its restart without queuing a new picture.
            // Ask for the same position once; only an actual new render may release playback.
            if(waitingForFirstSince==0)waitingForFirstSince=Stopwatch.GetTimestamp();
            else if(waitingForFirstSince>0 && Stopwatch.GetElapsedTime(waitingForFirstSince).TotalMilliseconds>=250)
            {
                waitingForFirstSince=-1;
                engine.Send("seek",Mpv.Seconds(m.Position),generation);
                log("first-frame-retry",new {generation,m.Position});
            }
        }
        if (!hasFrame || surface.Texture==null) return;
        if (first!=generation)
        {
            first=generation; panel=!startPlaying;
            History.RememberFile(file);
            firstQueued=(startTime,generation,m.Position);
            log("first-scene-frame",new {ms=Stopwatch.GetElapsedTime(startTime).TotalMilliseconds,m.Position,m.VideoPts,m.Width,m.Height,m.Decoder});
        }
        if (m.Restart!=lastRestart) { lastRestart=m.Restart; comfort?.Reset(); }
        if (target.HasValue && m.Restart>pendingRestart && surface.Frames+surface.Redraws>seekRenderCount && m.Paused &&
            (Math.Abs(m.Position-target.Value)<.1 || m.Ended || Stopwatch.GetElapsedTime(seekTime).TotalSeconds>1))
        {
            log("seek-scene-observed",new {target=target.Value,serial=surface.Frames+surface.Redraws,ms=Stopwatch.GetElapsedTime(seekTime).TotalMilliseconds,m.Position,m.VideoPts,errorSeconds=m.Position-target.Value,timeoutFallback=Math.Abs(m.Position-target.Value)>=.1 && !m.Ended});
            seekQueued=(seekTime,generation,target.Value,m.Position);
            target=null;
            if(resumeAfterSeek && !m.Ended)engine.Send("play","",generation);
        }
        var s=Snapshot(m);
        displayedOffset=s.ComfortEnabled && !target.HasValue ?
            comfort!.Step(scene,s,surface.Texture,updated,surface.WriteSerial) : default;
        if(s.ComfortEnabled && !ComfortAvailable)ClearComparison();
        scene.Draw(s,surface.Texture,displayedOffset,panel && shadeVideo);
#if !ANDROID
        if(updated)marker?.Observe(surface.Texture,m,layout,surface.Frames+surface.Redraws,surface.LastFlags);
#endif
    }
    internal bool PreviousFrameCompleted()
    {
        // StereoKit completes the previous frame before invoking the next
        // application's Step callback (sk_step_end then sk_step_begin).
        bool firstCompleted=firstQueued.HasValue;
        presentedOffset=displayedOffset;
        if(firstQueued is {} f)
        {
            log("first-step-complete",new {ms=Stopwatch.GetElapsedTime(f.Start).TotalMilliseconds,f.Generation,f.Position});
            // The first texture, scene pipeline and GPU submit can take many
            // source intervals to initialize. Keep both clocks held through
            // that work, then release playback from the displayed position.
            if(startPlaying && f.Generation==generation)engine.Send("play","",generation);
        }
        if(seekQueued is {} s)
            log("seek-step-complete",new {ms=Stopwatch.GetElapsedTime(s.Start).TotalMilliseconds,s.Generation,s.Target,s.Position});
        firstQueued=null;seekQueued=null;return firstCompleted;
    }
    internal object Metrics => new { media=engine.State, surface.Frames,surface.Redraws,surface.WriteSerial,lastRenderFlags=surface.LastFlags,projection=projection.ToString(),layout=layout.ToString(),fisheyeFov,formatStatus,swap,State.EyeOrderUncertain,panel,anchorPosition=anchor.position.ToString(),anchorForward=anchor.Forward.ToString(),captionDistance,comfortOn=ComfortOn,comfortPreferred,State.ComfortStrength,State.ComfortSensitivity,State.ComfortCapable,State.ComfortStatus,displayedOffset,presentedOffset,comfortApplied=State.ComfortApplied };
    internal void Dump(string prefix,float yaw,float pitch,bool unwrap)
    {
        if (!hasFrame || surface.Texture==null) throw new InvalidOperationException("No decoded frame available for eye capture");
        scene.Dump(prefix,State,surface.Texture,yaw,pitch,unwrap,displayedOffset);
        log("eye-dump",new { prefix,yaw,pitch,unwrap,engine.State.Position,displayedOffset });
    }
    internal void DumpPair(string prefix)
    {
        if(!hasFrame || surface.Texture==null)throw new InvalidOperationException("No frame for paired capture");
        var state=State;
        scene.Dump(prefix+"-off",state,surface.Texture,0,0,true,default);
        scene.Dump(prefix+"-on",state,surface.Texture,0,0,true,displayedOffset);
        log("paired-eye-dump",new {prefix,surface.Frames,state.Media.Position,displayedOffset,state.ComfortStatus});
    }
    internal bool RenderDesktopEye(Tex target)
    {
        var state = State;
        if (!hasFrame || surface.Texture is not {} texture || state.Media.Generation != generation || !state.Media.Loaded)
            return false;
        scene.RenderDesktopEye(target, state, texture, displayedOffset);
        return true;
    }
    public void Dispose() {
#if ANDROID
        HeadsetProfile.Checkpoint(engine.State,true);
#endif
        CancelQueueProbe(); FinishProbe("Idle"); engine.Stop();
#if !ANDROID
        marker?.Dispose();
#endif
 comfort?.Dispose(); surface.Dispose(); engine.Dispose(); Library.Dispose(); History.Dispose(); }
}
