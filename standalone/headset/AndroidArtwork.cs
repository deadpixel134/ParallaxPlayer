using Android.Graphics;
using Android.Media;
using StereoKit;
using Bitmap=Android.Graphics.Bitmap;
using Color=Android.Graphics.Color;
namespace ParallaxPlayer;

internal static class AndroidArtwork
{
    static MediaMetadataRetriever Open(string key) {
        var media=new MediaMetadataRetriever();
        try {
            string source=HeadsetSources.PlaybackPath(key);
            if(Uri.TryCreate(source,UriKind.Absolute,out var uri) && uri.Scheme is "https" or "http")
                media.SetDataSource(source,new Dictionary<string,string>());
            else media.SetDataSource(source);
            return media;
        } catch {media.Dispose();throw;}
    }
    internal static TimeSpan? Duration(string key) {
        try {using var media=Open(key);
            return long.TryParse(media.ExtractMetadata(MetadataKey.Duration),out long ms) && ms>0 ? TimeSpan.FromMilliseconds(ms):null;
        } catch(Exception){return null;}
    }
    internal static byte[]? Thumbnail(string key) {
        try {
            using var media=Open(key);
            using var frame=media.GetScaledFrameAtTime(-1,Option.ClosestSync,320,200);
            if(frame==null)return null;
            var hint=FormatHint.FromFilename(key);
            int w=frame.Width,h=frame.Height;
            if(hint.View!=Projection.Fisheye360){
                if(hint.Layout==Packing.SBS)w=Math.Max(1,w/2);
                if(hint.Layout==Packing.TB)h=Math.Max(1,h/2);
            }
            using var crop=Bitmap.CreateBitmap(240,154,Bitmap.Config.Argb8888!)!;
            using var canvas=new Canvas(crop);
            canvas.DrawColor(Color.Rgb(20,29,36));
            float scale=Math.Min(240f/w,154f/h);
            using var bounds=new Android.Graphics.Rect(0,0,w,h);
            using var dest=new RectF((240-w*scale)/2,(154-h*scale)/2,(240+w*scale)/2,(154+h*scale)/2);
            using var filter=new Paint(PaintFlags.FilterBitmap);
            canvas.DrawBitmap(frame,bounds,dest,filter);
            using var stream=new MemoryStream();
            crop.Compress(Bitmap.CompressFormat.Png!,100,stream);return stream.ToArray();
        }catch(Exception){return null;}
    }
    internal static byte[] Caption(string text,int width,int height) {
        using var bitmap=Bitmap.CreateBitmap(width,height,Bitmap.Config.Argb8888!)!;
        using var canvas=new Canvas(bitmap);
        using var paint=new Paint(PaintFlags.AntiAlias){Color=Color.White,TextAlign=Paint.Align.Center};
        paint.SetTypeface(Typeface.DefaultBold);
        List<string> lines=[];
        for(int size=48;size>=20;size-=4) {
            paint.TextSize=size;lines.Clear();
            foreach(string paragraph in text.Split('\n')){
                string rest=paragraph.TrimEnd('\r');
                if(rest.Length==0)lines.Add("");
                while(rest.Length>0){
                    int count=Math.Max(1,paint.BreakText(rest,true,width-32,null));
                    if(count<rest.Length && rest.LastIndexOf(' ',count-1,count) is int space && space>0)count=space;
                    lines.Add(rest[..count]);rest=rest[count..].TrimStart();
                }
            }
            if(lines.Count*paint.FontSpacing<=height-12)break;
        }
        float top=(height-lines.Count*paint.FontSpacing)/2;
        float half=Math.Min(width/2,lines.Select(str=>paint.MeasureText(str)).DefaultIfEmpty().Max()/2+12);
        using var bg=new Paint{Color=Color.Argb(200,0,0,0)};
        canvas.DrawRect(width/2-half,Math.Max(0,top-4),width/2+half,Math.Min(height,height-top+4),bg);
        foreach(string line in lines){canvas.DrawText(line,width/2,top-paint.Ascent(),paint);top+=paint.FontSpacing;}
        int[] pixels=new int[width*height];bitmap.GetPixels(pixels,0,width,0,0,width,height);
        byte[] bytes=new byte[pixels.Length*4];Buffer.BlockCopy(pixels,0,bytes,0,bytes.Length);return bytes;
    }
    internal static Material? Icon(char glyph) {
        string icon=glyph switch {
            Symbols.Home=>"⌂",Symbols.Back or Symbols.Left=>"←",Symbols.Forward or Symbols.Right=>"→",
            Symbols.Up=>"↑",Symbols.Refresh=>"↻",Symbols.Drives=>"▣",Symbols.Recent=>"◷",Symbols.Star=>"☆",
            Symbols.Starred=>"★",Symbols.Expand=>"⤢",Symbols.Settings=>"⚙",Symbols.Close or Symbols.Remove=>"×",
            Symbols.Add=>"+",Symbols.Prev=>"◀",Symbols.Next or Symbols.Play=>"▶",
            Symbols.Video=>"▸",Symbols.Link=>"↗",'\uEA37'=>"☷",'\uE8A9'=>"▦",_=>"•"};
        using var bmp=Bitmap.CreateBitmap(96,96,Bitmap.Config.Argb8888!)!;
        using var canvas=new Canvas(bmp);
        using var paint=new Paint(PaintFlags.AntiAlias){Color=Color.White,TextSize=72,TextAlign=Paint.Align.Center};
        if(glyph is Symbols.Trash or Symbols.Save or Symbols.Folder){
            paint.SetStyle(Paint.Style.Stroke);paint.StrokeWidth=6;paint.StrokeJoin=Paint.Join.Round;
            if(glyph==Symbols.Trash){
                canvas.DrawLine(19,26,77,26,paint);canvas.DrawLine(38,16,58,16,paint);
                canvas.DrawRoundRect(28,32,68,80,5,5,paint);
                canvas.DrawLine(41,42,41,67,paint);canvas.DrawLine(55,42,55,67,paint);
            }else if(glyph==Symbols.Save){
                canvas.DrawRoundRect(16,15,80,81,5,5,paint);
                canvas.DrawRect(31,16,62,38,paint);canvas.DrawRect(29,53,67,81,paint);
            }else{
                using var shape=new Android.Graphics.Path();
                shape.MoveTo(13,29);shape.LineTo(13,20);shape.LineTo(37,20);shape.LineTo(45,29);
                shape.LineTo(82,29);shape.LineTo(82,73);shape.LineTo(13,73);shape.Close();
                canvas.DrawPath(shape,paint);
            }
        } else canvas.DrawText(icon,48,48-(paint.Ascent()+paint.Descent())/2,paint);
        using var bytes=new MemoryStream();bmp.Compress(Bitmap.CompressFormat.Png!,100,bytes);
        var mat=Material.Unlit.Copy();mat.SetTexture("diffuse",Tex.FromMemory(bytes.ToArray()));
        mat.Transparency=Transparency.Blend;mat.DepthWrite=false;return mat;
    }
}
