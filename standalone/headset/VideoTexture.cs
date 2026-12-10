using System.Runtime.InteropServices;
using StereoKit;
namespace ParallaxPlayer;
internal sealed class VideoTexture: IDisposable
{
    [DllImport("headset")] static extern nint pp_render_create(nint core);
    [DllImport("headset")] static extern int pp_render(nint renderer,nint texture,int w,int h,int force,out ulong flags);
    [DllImport("headset")] static extern void pp_render_destroy(nint renderer);
    readonly nint renderer;
    public Tex? Texture{get;private set;}
    public ulong LastFlags{get;private set;}
    public long Frames{get;private set;}
    public long WriteSerial{get;private set;}
    public long Redraws{get;private set;}
    public VideoTexture(nint core) {
        renderer=pp_render_create(core);
        if(renderer==0) throw new InvalidOperationException("mpv GLES 렌더러 초기화 실패");
    }
    public bool Update(int width,int height,bool waitingForFirst=false) {
        if(width<1||height<1)return false;
        bool resize=Texture?.Width!=width || Texture.Height!=height;
        if(resize){
            Texture=Tex.RenderTarget(width,height,1,TexFormat.Rgba32Linear,TexFormat.None);
            Texture.AddressMode=TexAddress.Clamp;
        }
        int result=pp_render(renderer,Texture!.GetNativeSurface(),width,height,(resize||waitingForFirst)?1:0,out var flags);
        if(result<0)throw new InvalidOperationException("mpv GLES 프레임 출력 실패 ("+result+")");
        if(result==0)return false;
        LastFlags=flags;WriteSerial++;
        if((flags&1)==0)return false;
        if((flags&6)==0)Frames++;else Redraws++;
        return true;
    }
    public void Dispose()=>pp_render_destroy(renderer);
}
