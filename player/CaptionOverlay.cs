#if !ANDROID
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
#endif
using StereoKit;

namespace ParallaxPlayer;

// A single caption texture becomes ordinary binocular scene geometry. The
// same draw goes into headset views, simulator and per-eye captures.
internal sealed class CaptionOverlay
{
    const int Width=1280, Height=200;
    readonly Tex texture=new(TexType.ImageNomips,TexFormat.Bgra32);
    readonly Material material=Material.Unlit.Copy();
    Task<byte[]>? raster;
    string pending="", shown="";
    public CaptionOverlay()
    {
        material.Transparency=Transparency.Blend; material.DepthWrite=false;
        material.FaceCull=Cull.None; material.SetTexture("diffuse",texture);
    }
    static byte[] Rasterize(string text)
    {
#if ANDROID
        return AndroidArtwork.Caption(text,Width,Height);
#else
        using var bitmap=new Bitmap(Width,Height,PixelFormat.Format32bppArgb);
        using(var g=Graphics.FromImage(bitmap))
        using(var fmt=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter })
        using(var shadow=new SolidBrush(System.Drawing.Color.FromArgb(200,0,0,0)))
        {
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            float size=48;
            while(true)
            {
                using var font=PlayerFonts.Create(size,FontStyle.Bold,GraphicsUnit.Pixel);
                var measured=g.MeasureString(text,font,Width-32,fmt);
                if(measured.Height>Height-16 && size>20){size-=4;continue;}
                float w=Math.Min(Width,measured.Width+24),h=Math.Min(Height,measured.Height+8);
                g.FillRectangle(shadow,(Width-w)/2,(Height-h)/2,w,h);
                g.DrawString(text,font,Brushes.White,new RectangleF(16,0,Width-32,Height),fmt);
                break;
            }
        }
        var bits=bitmap.LockBits(new Rectangle(0,0,Width,Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try
        {
            byte[] pixels=new byte[Width*Height*4];
            for(int y=0;y<Height;y++)Marshal.Copy(bits.Scan0+y*bits.Stride,pixels,y*Width*4,Width*4);
            return pixels;
        }
        finally {bitmap.UnlockBits(bits);}
#endif
    }
    public void Draw(string caption,Pose camera,float distance,RenderList? target=null)
    {
        if(string.IsNullOrWhiteSpace(caption))return;
        if(raster?.IsCompleted==true)
        {
            var pixels=raster.GetAwaiter().GetResult();
            if(pending==caption) { texture.SetColors(Width,Height,pixels); shown=pending; }
            raster=null;
        }
        if(shown!=caption)
        {
            if(raster==null) {pending=caption;raster=Task.Run(()=>Rasterize(caption));}
            return;
        }
        var p=camera.position+camera.Forward*distance-camera.Up*(distance*.235f);
        float width=distance*.93f;
        var transform=Matrix.TRS(p,Quat.FromAngles(0,180,0)*camera.orientation,new Vec3(width,width*Height/Width,1));
        if(target==null)Mesh.Quad.Draw(material,transform);
        else target.Add(Mesh.Quad,material,transform,StereoKit.Color.White);
    }
}
