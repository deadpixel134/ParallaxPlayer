using System.Runtime.InteropServices;
using StereoKit;
using Vortice.Direct3D11;

namespace ParallaxPlayer;

// Both renderers own pipeline state on one immediate context. Switch the
// complete D3D11.1 state around mpv calls, including resource bindings.
internal sealed unsafe class VideoTexture : IDisposable
{
    readonly ID3D11DeviceContext1 context;
    readonly ID3DDeviceContextState mediaState;
    readonly nint renderer;
    public Tex? Texture { get; private set; }
    public ulong LastFlags { get; private set; }
    public long Frames { get; private set; }
    public long WriteSerial { get; private set; }
    public long Redraws { get; private set; }

    public VideoTexture(nint core)
    {
        var pointer = Backend.D3D11.D3DDevice;
        Marshal.AddRef(pointer);
        using var device = new ID3D11Device(pointer);
        using var device1 = device.QueryInterface<ID3D11Device1>();
        using var immediate = device.ImmediateContext;
        context = immediate.QueryInterface<ID3D11DeviceContext1>();
        mediaState = device1.CreateDeviceContextState<ID3D11Device>(CreateDeviceContextStateFlags.None,
            [device.FeatureLevel], out _);
        using var previous = context.SwapDeviceContextState(mediaState);
        try
        {
            fixed (byte* api = "d3d11"u8)
            {
                Mpv.Param* args = stackalloc Mpv.Param[] { new(1, api), new(21, &pointer), default };
                Mpv.Check(Mpv.mpv_render_context_create(out renderer, core, args));
            }
            Mpv.mpv_render_context_set_update_callback(renderer, (nint)(delegate* unmanaged<void*, void>)&Updated, 0);
        }
        finally { context.SwapDeviceContextState(previous).Dispose(); }
    }
    [UnmanagedCallersOnly]
    static void Updated(void* _) { } // XR paces updates even if playback is paused.

    public bool Update(int width, int height, bool waitingForFirst=false)
    {
        // A paused replacement may queue just one picture. libmpv can retire
        // it before the control thread publishes the new output dimensions.
        if (width < 1 || height < 1) return false;
        bool changed = (Mpv.mpv_render_context_update(renderer) & 1) != 0;
        if (Texture?.Width != width || Texture.Height != height)
        {
            Texture = Tex.RenderTarget(width, height, 1, TexFormat.Rgba32Linear, TexFormat.None);
            Texture.AddressMode = TexAddress.Clamp;
            changed = true;
        }
        Mpv.Frame frame = default;
        if (!changed && waitingForFirst)
        {
            Mpv.mpv_render_context_get_info(renderer,new(11,&frame));
            changed=(frame.Flags&1)!=0;
        }
        if (!changed) return false;
        var native = Texture.GetNativeSurface();
        int block = 0;
        Mpv.Param* args = stackalloc Mpv.Param[] { new(22, &native), new(12, &block), default };
        using var previous = context.SwapDeviceContextState(mediaState);
        try
        {
            Mpv.mpv_render_context_get_info(renderer, new(11, &frame));
            Mpv.Check(Mpv.mpv_render_context_render(renderer, args));
            WriteSerial++;
        }
        finally { context.SwapDeviceContextState(previous).Dispose(); }
        LastFlags = frame.Flags;
        if ((frame.Flags & 1) == 0) return false;
        if ((frame.Flags & 6) == 0) Frames++; else Redraws++;
        return true;
    }
    public void Dispose()
    {
        using (var previous = context.SwapDeviceContextState(mediaState))
        {
            Mpv.mpv_render_context_free(renderer);
            context.SwapDeviceContextState(previous).Dispose();
        }
        context.Dispose();
        mediaState.Dispose();
    }
}
