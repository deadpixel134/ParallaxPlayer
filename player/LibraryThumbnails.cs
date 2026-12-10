#if !ANDROID
using System.Drawing;
using System.Drawing.Imaging;
#endif
using System.Runtime.InteropServices;
using StereoKit;

namespace ParallaxPlayer;

internal sealed class LibraryThumbnails
{
    readonly record struct Key(string Path, DateTime Modified);
    readonly Dictionary<Key, Material?> cache = [];
    readonly Queue<Key> order = [];
    readonly Dictionary<string,Key> latest = new(StringComparer.OrdinalIgnoreCase);
    Task<byte[]?>? pending;
    Key loading;

    public Material? Find(string path) => Find(path,latest.TryGetValue(path,out var key) ? key.Modified : default);

    public Material? Find(string path, DateTime modified)
    {
        if (pending is { IsCompleted: true } result)
        {
            var bytes = result.GetAwaiter().GetResult();
            Material? material = null;
            if (bytes is not null && Tex.FromMemory(bytes) is { } texture)
            {
                material = Material.Unlit.Copy();
                material.SetTexture("diffuse",texture);
                material.FaceCull = Cull.None;
            }
            if (order.Count >= 48)
            {
                var evicted=order.Dequeue();
                cache.Remove(evicted);
                if (latest.GetValueOrDefault(evicted.Path)==evicted) latest.Remove(evicted.Path);
            }
            latest[loading.Path]=loading;
            order.Enqueue(loading);
            cache[loading] = material;
            pending = null;
        }
        var key = new Key(path,modified);
        if (cache.TryGetValue(key,out var stored)) return stored;
        if (pending is null)
        {
            loading = key;
            pending = Task.Run(() => Read(path));
        }
        return null;
    }

    internal static byte[]? Read(string path)
    {
#if ANDROID
        return AndroidArtwork.Thumbnail(path);
#else
        Guid iid = typeof(IShellItemImageFactory).GUID;
        IShellItemImageFactory? item = null;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (SHCreateItemFromParsingName(path,IntPtr.Zero,in iid,out item) < 0 || item is null) return null;
            const uint thumbnailOnly = 8;
            if (item.GetImage(new Size(320,200),thumbnailOnly,out handle) < 0 || handle == IntPtr.Zero) return null;
            using var source = Image.FromHbitmap(handle);
            using var image = new Bitmap(240,154,PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(System.Drawing.Color.FromArgb(20,29,36));
                var format = FormatHint.FromFilename(path);
                var crop = new Rectangle(0, 0, source.Width, source.Height);
                if (format.View != Projection.Fisheye360)
                {
                    if (format.Layout == Packing.SBS) crop.Width = Math.Max(1, crop.Width / 2);
                    if (format.Layout == Packing.TB) crop.Height = Math.Max(1, crop.Height / 2);
                }
                float scale = Math.Min((float)image.Width/crop.Width,(float)image.Height/crop.Height);
                float w = crop.Width*scale, h = crop.Height*scale;
                var target = new RectangleF((image.Width-w)/2,(image.Height-h)/2,w,h);
                graphics.DrawImage(source,target,crop,GraphicsUnit.Pixel);
            }
            using var stream = new MemoryStream();
            image.Save(stream,ImageFormat.Png);
            return stream.ToArray();
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException) { return null; }
        finally
        {
            if (handle != IntPtr.Zero) DeleteObject(handle);
            if (item is not null) Marshal.ReleaseComObject(item);
        }

#endif
    }

#if !ANDROID
    [ComImport,Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size,uint flags,out IntPtr bitmap);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr bind,in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
#endif
}
