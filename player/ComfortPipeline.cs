using System.Diagnostics;
using System.Runtime.InteropServices;
using StereoKit;
#if !ANDROID
using Vortice.Direct3D11;
using Vortice.DXGI;
#endif

namespace ParallaxPlayer;

public readonly record struct EyeOffset(float Left,float Right);
public sealed record GrayEyePair(byte[] Left,byte[] Right,int Width,int Height,int LeftStride,int RightStride,double Timestamp);
public readonly record struct ComfortEstimate(float LeftUV,float RightUV,float Confidence,double AgeSeconds);
public interface IComfortEstimator : IDisposable
{
    // Calls are serialized on a worker. Positive offsets sample toward image right.
    ComfortEstimate Estimate(GrayEyePair frame);
    void Reset();
}

internal interface IPlayerComfort : IDisposable
{
    string Status { get; }
    string? Reason => null;
    void Reset();
    EyeOffset Step(MovieScene scene,PlayerState state,Tex movie,bool newFrame,long sourceFrame);
}

// UV offsets are per eye. The detector measures binocular disparity in a 480-pixel eye.
internal sealed class ComfortResponse
{
    EyeOffset accepted, current;
    long lastTick;

    public void Reset()
    {
        accepted=current=default;
        lastTick=0;
    }

    public EyeOffset Follow(EyeOffset measured, PlayerState state)
    {
        long now=Stopwatch.GetTimestamp();
        double dt=lastTick==0 ? 0 : Math.Min(.05,Stopwatch.GetElapsedTime(lastTick,now).TotalSeconds);
        lastTick=now;
        var (deadband, seconds, speed)=state.ComfortSensitivity switch
        {
            0 => (1.5, .36, 18.0),
            1 => (.75, .17, 35.0),
            _ => (0.0, 0.0, 64.0)
        };
        const double units=2*480;
        if (measured==default || Math.Max(Math.Abs(measured.Left-accepted.Left),
            Math.Abs(measured.Right-accepted.Right))*units >= deadband)
            accepted=measured;
        double gain=state.ComfortStrength/100.0;
        double blend=seconds==0 ? 1 : 1-Math.Exp(-dt/seconds);
        double maxStep=speed*dt/units;
        float Advance(float value, float target)
        {
            double delta=target*gain-value;
            if (Math.Abs(delta)<.000001) return (float)(target*gain);
            return (float)(value+Math.Clamp(delta*blend,-maxStep,maxStep));
        }
        return current=new(Advance(current.Left,accepted.Left),Advance(current.Right,accepted.Right));
    }
}

#if !ANDROID
internal sealed class ComfortPipeline : IPlayerComfort
{
    public string Status {get;private set;}="Analyzing";
    const int Width=160, Height=96;
    readonly ComfortResponse response=new();
    readonly IComfortEstimator estimator;
    readonly ID3D11Device device;
    readonly ID3D11DeviceContext context;
    readonly ID3D11Texture2D[] staging=new ID3D11Texture2D[2], source=new ID3D11Texture2D[2];
    readonly Tex[] targets=new Tex[2];
    readonly Thread worker;
    readonly AutoResetEvent wake=new(false);
    readonly object sync=new();
    GrayEyePair? queued;
    int epoch;
    bool stopping,pending;
    long lastSubmit,readStart;
    double readPts;
    (ComfortEstimate Estimate,long Sampled,int Epoch) latest;
    public ComfortPipeline(IComfortEstimator estimator)
    {
        this.estimator=estimator;
        var ptr=Backend.D3D11.D3DDevice; Marshal.AddRef(ptr);
        device=new ID3D11Device(ptr);
        context=device.ImmediateContext;
        for(int i=0;i<2;i++)
        {
            targets[i]=Tex.RenderTarget(Width,Height,1,TexFormat.Rgba32,TexFormat.None);
            var p=targets[i].GetNativeSurface(); Marshal.AddRef(p);
            source[i]=new ID3D11Texture2D(p);
            var desc=source[i].Description;
            desc.Usage=ResourceUsage.Staging; desc.BindFlags=BindFlags.None;
            desc.CPUAccessFlags=CpuAccessFlags.Read; desc.MiscFlags=ResourceOptionFlags.None;
            staging[i]=device.CreateTexture2D(desc);
        }
        worker=new Thread(Work){IsBackground=true,Name="Stereo comfort"}; worker.Start();
    }
    public void Reset() { response.Reset(); lock(sync) { epoch++; queued=null; latest=default; } pending=false; Status="Analyzing"; wake.Set(); }
    public EyeOffset Step(MovieScene scene,PlayerState s,Tex movie,bool newFrame,long sourceFrame)
    {
        if(pending && TryRead(out var pair))
        {
            pending=false;
            lock(sync) { queued=pair; queuedSample=readStart; } wake.Set();
        }
        if(!pending && newFrame && Stopwatch.GetElapsedTime(lastSubmit).TotalMilliseconds>=100)
        {
            for(int i=0;i<2;i++)
            {
                scene.RenderEye(targets[i],i,s,movie,s.Anchor,60,false);
                context.CopyResource(staging[i],source[i]);
            }
            readPts=s.Media.VideoPts ?? s.Media.Position; lastSubmit=readStart=Stopwatch.GetTimestamp(); pending=true;
        }
        lock(sync)
        {
            if(latest.Epoch!=epoch || latest.Sampled==0) return default;
            double age=Stopwatch.GetElapsedTime(latest.Sampled).TotalSeconds+latest.Estimate.AgeSeconds;
            var result=Bound(latest.Estimate,age);
            if (result==default) response.Reset();
            else result=response.Follow(result,s);
            Status=result==default?"Vetoed":"Applied";
            return result;
        }
    }
    internal static EyeOffset Bound(ComfortEstimate e,double age)
    {
        if (!float.IsFinite(e.LeftUV)||!float.IsFinite(e.RightUV)||!float.IsFinite(e.Confidence)||
            e.Confidence<0.5 || !double.IsFinite(age) || age<0 || age>=0.5) return default;
        float gain=(float)Math.Clamp((0.5-age)/0.2,0,1);
        return new(gain*Math.Clamp(e.LeftUV,-.02f,.02f),gain*Math.Clamp(e.RightUV,-.02f,.02f));
    }
    unsafe bool TryRead(out GrayEyePair? pair)
    {
        pair=null;
        var maps=new MappedSubresource[2]; int mapped=0;
        try
        {
            for (;mapped<2;mapped++)
            {
                var result=context.Map(staging[mapped],0,MapMode.Read,Vortice.Direct3D11.MapFlags.DoNotWait,out maps[mapped]);
                if(result.Code==unchecked((int)0x887A000A)) return false;
                result.CheckError();
            }
            byte[][] gray=[new byte[Width*Height],new byte[Width*Height]];
            for(int i=0;i<2;i++) for(int y=0;y<Height;y++)
            {
                byte* row=(byte*)maps[i].DataPointer+y*maps[i].RowPitch;
                for(int x=0;x<Width;x++,row+=4) gray[i][y*Width+x]=(byte)((54*row[0]+183*row[1]+19*row[2]+128)>>8);
            }
            pair=new(gray[0],gray[1],Width,Height,Width,Width,readPts);
            return true;
        }
        finally { for(int i=0;i<mapped;i++) context.Unmap(staging[i],0); }
    }
    long queuedSample;
    void Work()
    {
        int seen=-1;
        while(true)
        {
            wake.WaitOne();
            GrayEyePair? pair; int version; long stamp;
            lock(sync) { if(stopping)return; pair=queued; queued=null; version=epoch; stamp=queuedSample; }
            try
            {
                if(seen!=version) { estimator.Reset(); seen=version; }
                if(pair==null)continue;
                var e=estimator.Estimate(pair);
                lock(sync) { if(epoch==version) latest=(e,stamp,version); }
            }
            catch(Exception e) { Console.Error.WriteLine("Comfort estimator: "+e.Message); lock(sync)latest=default; }
        }
    }
    public void Dispose()
    {
        lock(sync)stopping=true;
        wake.Set(); worker.Join(); wake.Dispose(); estimator.Dispose();
        foreach(var resource in staging.Concat(source)) resource.Dispose();
        device.Dispose(); // owns the cached ImmediateContext
    }
}

#endif
