using System.Diagnostics;
using System.Runtime.InteropServices;
using StereoKit;

namespace ParallaxPlayer;

internal sealed class NativeComfort : IPlayerComfort
{
#if ANDROID
    const string Library="headset";
#else
    const string Library="parallax_comfort.dll";

#endif
    [StructLayout(LayoutKind.Sequential)]
    struct Stats
    {
        public long Token;
        public float Shift,Target,Limit,Status;
        public double PrepareMs,MatchMs,FieldMs,CenterShift,PeakShift,Coverage;
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int pc_gpu_create(nint device,out nint instance);
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int pc_gpu_measure_focus(nint instance,nint movie,uint packing,int swap,int fresh,long token,float u,float v);
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int pc_gpu_poll(nint instance,out Stats stats);
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern void pc_gpu_destroy(nint instance);

    readonly record struct Submission(long Token, long Frame, Vec2 Focus, double Time);
    readonly Queue<Submission> pending = new(2);
    readonly Action<string,object>? trace;
    nint context;
    long token, firstToken, lastFrame = -1, measuredFrame = -1;
    readonly ComfortResponse response=new();
    double nextSample, lastMeasurement, requested;
    double samplePeriod = .033;
    Vec2 lastFocus = new(-1,-1), measuredFocus;
    bool fresh = true, failed;
    Tex? lastMovie;
    (Packing Packing,bool Swap) geometry;
    public string Status { get; private set; } = "Analyzing";
    public string? Reason { get; private set; }

    public NativeComfort(Action<string,object>? trace)
    {
        this.trace=trace;
        Marshal.ThrowExceptionForHR(pc_gpu_create(
#if ANDROID
            0,
#else
            Backend.D3D11.D3DDevice,
#endif
            out context));
    }

    public void Reset()
    {
        firstToken=token+1;
        fresh=true;
        measuredFrame=lastFrame=-1;
        lastMovie=null;
        lastFocus=new(-1,-1);
        nextSample=lastMeasurement=requested=0;
        response.Reset();
        Status=failed?"Unavailable":"Analyzing";
        Reason=null;
    }

    EyeOffset Fail(int hr)
    {
        failed=true;
        Reset();
        Dispose();
        trace?.Invoke("comfort-gpu-error",new {hr});
        Console.Error.WriteLine($"Stereo correction disabled (0x{hr:X8})");
        return default;
    }
    // Same VR180 equirectangular convention as video.hlsl, before SBS/TB packing or eye swap.
    internal static Vec2 HeadFocus(Vec3 direction)
    {
        if (!float.IsFinite(direction.x + direction.y + direction.z) || direction.z >= 0)
            return new(-1,-1);
        return new(.5f + MathF.Atan2(direction.x,-direction.z)/MathF.PI,
                   .5f - MathF.Asin(Math.Clamp(direction.y,-1,1))/MathF.PI);
    }

    public EyeOffset Step(MovieScene scene,PlayerState state,Tex movie,bool newFrame,long sourceFrame)
    {
        if(failed)return default;
        if(geometry!=(state.Layout,state.Swap) || !ReferenceEquals(movie,lastMovie))
        {
            Reset(); geometry=(state.Layout,state.Swap); lastMovie=movie;
        }
        double now=Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        var focus=HeadFocus(state.Anchor.orientation.Inverse * Input.Head.Forward);
        bool inView=focus.x>=0;
        bool paused=state.Media.Paused || state.Media.Ended;
        while(pending.Count>0)
        {
            int result=pc_gpu_poll(context,out var sample);
            if(result<0)return Fail(result);
            if(result==0)break;
            var job=pending.Dequeue();
            if(job.Token!=sample.Token)return Fail(unchecked((int)0x80004005));
            if(job.Token<firstToken || !inView || Vec2.DistanceSq(job.Focus,focus)>.08f*.08f ||
               now-job.Time>.35) continue;

            double cost=sample.PrepareMs+sample.MatchMs+sample.FieldMs;
            samplePeriod=cost>2 ? .10 : cost>1 ? .066 : .033;
            lastMeasurement=now;
            measuredFrame=job.Frame;
            measuredFocus=job.Focus;
            if(sample.Status==2)
            {
                response.Reset();
                requested=0;
                Reason="장면 전환";
            }
            else if(sample.Status==1)
            {
                // Signed binocular disparity in a 480-pixel, 180-degree eye.
                // Split it equally across the two complete eye views.
                requested=Math.Clamp(sample.Target,-16,16);
                if(Math.Abs(requested)<.5)requested=0;
                Reason=requested==0 ? "시야 중앙 정렬됨" : null;
            }
            else
            {
                requested=0;
                Reason="시야 중앙의 좌우 대응 확인 중";
            }
            trace?.Invoke("comfort-focus",new { job.Token,job.Frame,status=sample.Status,
                disparity=sample.Target,confidence=sample.Limit,gpuMs=cost,requested });
        }

        bool moved=Vec2.DistanceSq(focus,lastFocus)>.003f*.003f;
        if(inView && pending.Count<2 && now>=nextSample &&
           (fresh || sourceFrame!=lastFrame || moved || (requested==0 && now-lastMeasurement>.2)))
        {
            int hr;
            long id=++token;
            try { hr=pc_gpu_measure_focus(context,movie.GetNativeSurface(),(uint)state.Layout,
                state.Swap?1:0,fresh?1:0,id,focus.x,focus.y); }
            catch(EntryPointNotFoundException){return Fail(unchecked((int)0x80004001));}
            if(hr<0)return Fail(hr);
            nextSample=now+samplePeriod;
            if(hr==0)
            {
                pending.Enqueue(new(id,sourceFrame,focus,now));
                lastFrame=sourceFrame;
                lastFocus=focus;
                fresh=false;
            }
        }
        bool samePausedView=paused && measuredFrame==sourceFrame && Vec2.DistanceSq(focus,measuredFocus)<.003f*.003f;
        if(!inView || (!samePausedView && now-lastMeasurement>.35))
        {
            requested=0;
            Reason=!inView ? "VR180 시야 범위 밖" : "새 프레임 분석 대기";
        }
        float perEye=(float)(requested/(2*480));
        var offset=response.Follow(new(perEye,-perEye),state);
        Status=offset!=default?"Applied":lastMeasurement==0?"Analyzing":"Vetoed";
        return offset;
    }
    public void Dispose(){if(context!=0){pc_gpu_destroy(context);context=0;}}
}
