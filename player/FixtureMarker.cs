using System.Diagnostics;
using System.Runtime.InteropServices;
using StereoKit;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace ParallaxPlayer;

// Opt-in instrumentation for validation/fixture.json's v2 marker. Copy one
// scanline from the actual decoded GPU surface, then poll a staging ring.
// The timestamp belongs to submission, not to a later successful CPU map.
internal sealed class FixtureMarker : IDisposable
{
    sealed record Sample(long Clock,int Generation,int Scale,double Position,double? AudioPts,long Render,ulong Flags);
    readonly ID3D11Device device;
    readonly ID3D11DeviceContext context;
    readonly ID3D11Texture2D[] slots=new ID3D11Texture2D[4];
    readonly Sample?[] samples=new Sample?[4];
    readonly Action<string,object> log;
    ID3D11Texture2D? input;
    int read,write,count;
    public int Unobserved { get; private set; }
    public FixtureMarker(Action<string,object> log)
    {
        this.log=log;
        var ptr=Backend.D3D11.D3DDevice; Marshal.AddRef(ptr);
        device=new(ptr); context=device.ImmediateContext;
        for(int i=0;i<slots.Length;i++)
            slots[i]=device.CreateTexture2D(new Texture2DDescription(Vortice.DXGI.Format.R8G8B8A8_UNorm,640,1,1,1,BindFlags.None,ResourceUsage.Staging,CpuAccessFlags.Read));
    }
    public void Observe(Tex texture,MediaState state,Packing layout,long render,ulong flags)
    {
        int eyeWidth=layout==Packing.SBS ? texture.Width/2 : texture.Width;
        int scale=eyeWidth/720;
        int ox=260,oy=252;
        if(layout==Packing.Mono && texture.Width*1L==texture.Height*2L) {scale=texture.Height/720;ox=620;}
        if(scale is <1 or >4 || (oy+16)*scale>=texture.Height || (ox+160)*scale>texture.Width) return;
        if(count==slots.Length) {Unobserved++;return;}
        var ptr=texture.GetNativeSurface();
        if(input?.NativePointer!=ptr)
        {
            input?.Dispose(); Marshal.AddRef(ptr); input=new(ptr);
        }
        var region=new Box(ox*scale,(oy+16)*scale,0,(ox+160)*scale,(oy+16)*scale+1,1);
        context.CopySubresourceRegion(slots[write],0,0,0,0,input,0,region);
        samples[write]=new(Stopwatch.GetTimestamp(),state.Generation,scale,state.Position,state.AudioPts,render,flags);
        write=(write+1)%slots.Length;count++;
    }
    public unsafe void Poll()
    {
        // The same display clock is sampled in both original and corrected fixture runs.
        log("fixture-display",new {Clock=Stopwatch.GetTimestamp()});
        while(count>0)
        {
            var result=context.Map(slots[read],0,MapMode.Read,MapFlags.DoNotWait,out var map);
            if(result.Code==unchecked((int)0x887A000A))return;
            result.CheckError();
            var sample=samples[read]!;
            int id=0,flash,black;
            try
            {
                byte* row=(byte*)map.DataPointer;
                for(int bit=0;bit<10;bit++)if(row[(58+11*bit)*sample.Scale*4]>128)id|=1<<bit;
                flash=row[16*sample.Scale*4];black=row[40*sample.Scale*4];
            }
            finally{context.Unmap(slots[read],0);}
            log("fixture-marker",new {sample.Clock,sample.Generation,sample.Position,sample.AudioPts,sample.Render,sample.Flags,id,flash,black,Unobserved});
            samples[read]=null;read=(read+1)%slots.Length;count--;
        }
    }
    public void Dispose()
    {
        input?.Dispose(); foreach(var slot in slots)slot.Dispose();context.Dispose();device.Dispose();
    }
}
