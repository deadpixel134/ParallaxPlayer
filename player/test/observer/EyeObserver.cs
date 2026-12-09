using ParallaxPlayer;
using System.Runtime.Versioning;
using System.Security.Cryptography;

[SupportedOSPlatform("windows")]
public sealed class EyeObserver : IComfortEstimator
{
    public ComfortEstimate Estimate(GrayEyePair p)
    {
        if(p.LeftStride<p.Width || p.RightStride<p.Width || p.Left.Length<p.Height*p.LeftStride || p.Right.Length<p.Height*p.RightStride)
            throw new InvalidDataException("Invalid eye stride or length");
        var left=Convert.ToHexString(SHA256.HashData(p.Left));
        var right=Convert.ToHexString(SHA256.HashData(p.Right));
        Console.WriteLine($"eye-observer {p.Width}x{p.Height} {p.Timestamp:F3} {left} {right}");
        return default;
    }
    public void Reset()=>Console.WriteLine("eye-observer reset");
    public void Dispose() { }
}
