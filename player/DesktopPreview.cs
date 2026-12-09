using System.Runtime.InteropServices;
using StereoKit;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ParallaxPlayer;

// All calls run on the existing render thread. The decoder texture stays on its GPU.
// The child HWND is letterboxed by its parent. DXGI scales the fixed-size surface.
internal sealed class DesktopPreview : IDisposable
{
    internal const int Width = 960, Height = 540;
    readonly ID3D11Device device;
    readonly ID3D11DeviceContext context;
    readonly IDXGISwapChain1 chain;
    readonly ID3D11Texture2D back, source;
    readonly ID3D11RenderTargetView blank;
    readonly Tex target;

    internal DesktopPreview(nint hwnd)
    {
        var pointer = Backend.D3D11.D3DDevice;
        Marshal.AddRef(pointer);
        device = new(pointer);
        context = device.ImmediateContext;
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();
        chain = factory.CreateSwapChainForHwnd(device, hwnd, new SwapChainDescription1(
            Width, Height, Format.R8G8B8A8_UNorm, false, Usage.RenderTargetOutput, 2,
            Scaling.Stretch, SwapEffect.Discard, AlphaMode.Ignore));
        back = chain.GetBuffer<ID3D11Texture2D>(0);
        blank = device.CreateRenderTargetView(back);
        target = Tex.RenderTarget(Width, Height, 1, TexFormat.Rgba32, TexFormat.Depth16);
        var native = target.GetNativeSurface();
        Marshal.AddRef(native);
        source = new(native);
    }

    internal bool Draw(PlayerSession session)
    {
        if (session.RenderDesktopEye(target)) context.CopyResource(back, source);
        else context.ClearRenderTargetView(blank, new Vortice.Mathematics.Color4(0, 0, 0, 1));
        var result = chain.Present(0, PresentFlags.DoNotWait);
        if (result.Code == unchecked((int)0x887A000A)) return false; // DXGI_ERROR_WAS_STILL_DRAWING
        result.CheckError();
        return true;
    }

    public void Dispose()
    {
        source.Dispose();
        blank.Dispose();
        back.Dispose();
        chain.Dispose();
        context.Dispose();
        device.Dispose();
    }
}
