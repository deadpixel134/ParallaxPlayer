using System.Text.RegularExpressions;

namespace ParallaxPlayer;

internal readonly record struct FormatHint(Projection? View = null, Packing? Layout = null,
                                           bool? Swap = null, float Fov = 180, bool Unsupported = false)
{
    public bool Complete => View.HasValue && Layout.HasValue;

    internal static FormatHint FromFilename(string path)
    {
#if ANDROID
        path = HeadsetSources.FormatName(path);
#endif
        string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
        // Exporters often join projection and packing into one tag, e.g. VR180SBS or 180LR.
        stem = Regex.Replace(stem, @"(?<![A-Z0-9])((?:VR)?(?:180|360))[_-]?(SBS|LR|RL|TB|OU)(?![A-Z0-9])", "$1_$2");
        stem = Regex.Replace(stem, @"(?<![A-Z0-9])(SBS|LR|RL|TB|OU)[_-]?((?:VR)?(?:180|360))(?![A-Z0-9])", "$1_$2");
        var words = Regex.Split(stem, "[^A-Z0-9]+");
        bool Has(params string[] tokens) => words.Any(tokens.Contains);
        Packing? packing = Has("3DV", "TB", "BT", "OU", "UO", "TAB", "HTAB", "FTAB") ? Packing.TB
                           : Has("3DH", "SBS", "LR", "RL", "HSBS", "FSBS")           ? Packing.SBS
                           : Has("MONO", "2D")                                       ? Packing.Mono
                                                                                     : null;
        bool Angle(string a) =>
            Has("VR" + a, a + "VR", a + "X180") || Has(a) && packing != null;
        var lens = Regex.Match(
            stem, @"(?:^|[^A-Z0-9])(?:DUAL)?(?:FISH[ _-]?EYE|MKX|RF52)(?:[ _-]?(\d{2,3}))?(?=$|[^A-Z0-9])");
        float fov = 180;
        if (lens.Success)
        {
            if (float.TryParse(lens.Groups[1].Value, out var angle) && angle >= 90 && angle <= 240)
                fov = angle;
            else
            {
                var explicitFov = Regex.Match(stem, @"(?:^|[^A-Z0-9])(?:FOV[ _-]?(\d{2,3})|(\d{2,3})°)(?=$|[^A-Z0-9])");
                var degrees = explicitFov.Groups[1].Success ? explicitFov.Groups[1] : explicitFov.Groups[2];
                if (int.TryParse(degrees.Value, out int n) && n is >= 90 and <= 240)
                    fov = n;
            }
        }
        bool opposed = lens.Success &&
                       (Angle("360") || lens.Groups[1].Value == "360" || Has("BACKTOBACK", "OPPOSED"));
        Projection? view = opposed             ? Projection.Fisheye360
                           : lens.Success      ? Projection.Fisheye
                           : Angle("360")      ? Projection.VR360
                           : Angle("180")      ? Projection.VR180
                           : Has("FLAT", "2D") ? Projection.Flat
                                               : null;
        bool? swap = Has("RL", "BT", "UO") ? true : Has("LR", "TB", "OU") ? false : null;
        return new(view, packing, swap, fov);
    }

    internal FormatHint WithStereoMetadata(string value)
    {
        var layout = value switch { "sbs2l" or "sbs2r" => Packing.SBS, "ab2l" or "ab2r" => Packing.TB,
                                    _ => (Packing?)null };
        if (layout == null || Layout.HasValue && Layout != layout)
            return this;
        return this with { Layout = layout, Swap = Swap ?? value.EndsWith('r') };
    }
}

internal readonly record struct FormatDecision(Projection? View, Packing? Layout, string Evidence,
                                               bool? Swap = null)
{
    internal bool Decided => View.HasValue && Layout.HasValue;
}

// The decoder scales the packed picture to a fixed analysis raster. All tests use
// normalized eye coordinates; the physical aspect is retained for the lens-circle fit.
internal sealed class FormatImage(byte[] gray, int width, int height, double packedAspect)
{
    readonly record struct Region(int X, int Y, int W, int H);
    Region Eye(Packing layout,
               int eye) => layout switch { Packing.SBS => new(eye * (width / 2), 0, width / 2, height),
                                           Packing.TB => new(0, eye *(height / 2), width, height / 2),
                                           _ => new(0, 0, width, height) };
    int Pixel(Region r, double u,
              double v) => gray[(r.Y + Math.Clamp((int)(v * r.H), 0, r.H - 1)) * width + r.X +
                                Math.Clamp((int)(u * r.W), 0, r.W - 1)];
    bool HasScene()
    {
        int textured = 0;
        for (int ty = 0; ty < 6; ty++)
            for (int tx = 0; tx < 8; tx++)
            {
                double gx = 0, gy = 0;
                int n = 0;
                for (int y = 1 + ty * height / 6; y < (ty + 1) * height / 6 - 1; y += 2)
                    for (int x = 1 + tx * width / 8; x < (tx + 1) * width / 8 - 1; x += 2)
                    {
                        int i = y * width + x;
                        gx += Math.Abs(gray[i + 1] - gray[i - 1]);
                        gy += Math.Abs(gray[i + width] - gray[i - width]);
                        n++;
                    }
                if (Math.Min(gx, gy) > 2 * n)
                    textured++;
            }
        return textured >= 14;
    }
    bool Lens(Region rect, double aspect)
    {
        double rx = .5 * Math.Min(1, 1 / aspect), ry = .5 * Math.Min(1, aspect);
        int outside = 0, black = 0, inside = 0, visible = 0, transitions = 0;
        for (int i = 0; i < 48; i++)
        {
            double theta = 2 * Math.PI * (i + .5) / 48;
            double x = rx * Math.Cos(theta), y = ry * Math.Sin(theta);
            int inner = Pixel(rect, .5 + .86 * x, .5 + .86 * y);
            inside++;
            if (inner > 28)
                visible++;
            double u = .5 + 1.10 * x, v = .5 + 1.10 * y;
            if (u < 0 || u >= 1 || v < 0 || v >= 1)
                continue;
            int outer = Pixel(rect, u, v);
            outside++;
            if (outer <= 20)
                black++;
            if (inner - outer > 22)
                transitions++;
        }
        return outside >= 16 && black >= outside * .90 && visible >= inside * .70 &&
               transitions >= outside * .64;
    }
    // Uniqueness removes repeated tiles and gratings. Distributed, horizontally
    // displaced matches distinguish stereo from an ordinary image or duplicated title.
    double Stereo(Packing packing)
    {
        var a = Eye(packing, 0);
        var b = Eye(packing, 1);
        int search = Math.Clamp(a.W / 10, 5, 15), matched = 0, displaced = 0, attempted = 0;
        int zones = 0;
        Span<int> costs = stackalloc int[2 * search + 1];
        for (int j = 0; j < 6; j++)
            for (int i = 0; i < 8; i++)
            {
                int x = search + 4 + i * (a.W - 2 * search - 9) / 7, y = 4 + j * (a.H - 9) / 5;
                if (x - search < 2 || x + search + 2 >= a.W)
                    continue;
                int Sum(int dx)
                {
                    int sad = 0;
                    for (int yy = -2; yy <= 2; yy++)
                        for (int xx = -2; xx <= 2; xx++)
                            sad += Math.Abs(gray[(a.Y + y + yy) * width + a.X + x + xx] -
                                            gray[(b.Y + y + yy) * width + b.X + x + dx + xx]);
                    return sad;
                }
                double sum = 0, sq = 0;
                for (int yy = -2; yy <= 2; yy++)
                    for (int xx = -2; xx <= 2; xx++)
                    {
                        int value = gray[(a.Y + y + yy) * width + a.X + x + xx];
                        sum += value;
                        sq += value * value;
                    }
                double sigma = Math.Sqrt(Math.Max(0, sq / 25 - sum * sum / 625));
                if (sigma < 5)
                    continue;
                attempted++;
                int best = 0, first = int.MaxValue, second = int.MaxValue;
                for (int d = -search; d <= search; d++)
                {
                    int sad = costs[d + search] = Sum(d);
                    if (sad < first)
                    {
                        best = d;
                        first = sad;
                    }
                }
                for (int d = -search; d <= search; d++)
                    if (Math.Abs(d - best) > 1)
                        second = Math.Min(second, costs[d + search]);
                if (Math.Abs(best) == search || first >= second * .79 || first / 25.0 > sigma * .75 + 1.8)
                    continue;
                matched++;
                if (best != 0)
                    displaced++;
                zones |= 1 << ((i >= 4 ? 1 : 0) + (j >= 3 ? 2 : 0));
            }
        return attempted >= 10 && matched >= 9 && displaced >= 3 && zones == 15
                   ? (double)matched / attempted
                   : 0;
    }
    // Lens exposure and a small vertical offset can make absolute pixel differences
    // unreliable in filmed stereo. Compare local contrast in the two eye images.
    bool PhotographicStereo(Packing layout)
    {
        var left = Eye(layout, 0);
        var right = Eye(layout, 1);
        int radius = Math.Clamp(left.W / 7, 8, 25);
        int matched = 0, shifted = 0, zones = 0, textured = 0;
        Span<double> scores = stackalloc double[2 * radius + 1];
        for (int j = 0; j < 6; j++)
        for (int i = 0; i < 8; i++)
        {
            int x = radius + 4 + i * (left.W - 2 * radius - 9) / 7;
            int y = 7 + j * (left.H - 15) / 5;
            int sum = 0, square = 0;
            for (int dy = -3; dy <= 3; dy++)
            for (int dx = -3; dx <= 3; dx++)
            {
                int a = gray[(left.Y+y+dy)*width+left.X+x+dx];
                sum += a; square += a*a;
            }
            double variance = 49.0*square - sum*sum;
            if (variance < 49*49*25) continue;
            textured++;
            int best = 0;
            for (int d = -radius; d <= radius; d++)
            {
                double peak = -1;
                for (int v = -2; v <= 2; v++)
                {
                    int bsum=0, bsquare=0, product=0;
                    for (int dy=-3; dy<=3; dy++)
                    for (int dx=-3; dx<=3; dx++)
                    {
                        int a=gray[(left.Y+y+dy)*width+left.X+x+dx];
                        int b=gray[(right.Y+y+dy+v)*width+right.X+x+dx+d];
                        bsum+=b; bsquare+=b*b; product+=a*b;
                    }
                    double denom = variance * (49.0*bsquare - bsum*bsum);
                    if (denom>0) peak=Math.Max(peak,(49.0*product-sum*bsum)/Math.Sqrt(denom));
                }
                scores[d+radius]=peak;
                if (d==-radius || peak>scores[best+radius]) best=d;
            }
            if (Math.Abs(best)==radius || scores[best+radius]<.84) continue;
            double rival=-1;
            for(int d=-radius;d<=radius;d++)
                if(Math.Abs(d-best)>2) rival=Math.Max(rival,scores[d+radius]);
            if(scores[best+radius]-rival < .065) continue;
            matched++;
            if(best!=0) shifted++;
            zones |= 1 << ((i>=4?1:0)+(j>=3?2:0));
        }
        return matched>=9 && matched>=.34*textured && shifted>=5 &&
               System.Numerics.BitOperations.PopCount((uint)zones)>=3;
    }

    Projection? Spherical(Region eye, double aspect)
    {
        // Equirectangular pole rows compress longitudes together. A 360 view
        // additionally wraps across both side edges. Aspect alone proves neither.
        double Variation(double v)
        {
            double total = 0;
            for (int i = 1; i < 48; i++)
                total += Math.Abs(Pixel(eye, i / 48.0, v) - Pixel(eye, (i - 1) / 48.0, v));
            return total / 47;
        }
        double middle = (Variation(.32) + Variation(.5) + Variation(.68)) / 3;
        if (middle < 5 || Math.Max(Variation(.015), Variation(.985)) > middle * .33)
            return null;
        // Letterbox bars also have low variation. Require illuminated polar samples.
        foreach (double v in new[] { .015, .985 })
            if (Enumerable.Range(0, 12).Count(x => Pixel(eye, (x + .5) / 12, v) > 22) < 8)
                return null;
        // A constant sky or floor band has no narrowing longitude detail. Sample
        // several latitudes on each side to distinguish a band from convergence.
        bool Tapers(double pole, double direction)
        {
            double edge = Variation(pole);
            double near = Variation(pole + direction * .075);
            double inner = Variation(pole + direction * .18);
            return near > edge + .35 && inner > near + .35;
        }
        if (!Tapers(.015, 1) || !Tapers(.985, -1))
            return null;
        if (aspect is >= .85 and <= 1.16)
            return Projection.VR180;
        if (aspect is >= 1.7 and <= 2.3)
        {
            double seam = 0;
            for (int y = 1; y < 24; y++)
                seam += Math.Abs(Pixel(eye, .004, y / 24.0) - Pixel(eye, .996, y / 24.0));
            if (seam / 23 < Math.Max(8, middle * .9))
                return Projection.VR360;
        }
        return null;
    }
    internal FormatDecision Classify(FormatHint hint)
    {
        if (!HasScene())
            return new(null, null, "low texture or title");
        double sbs = Stereo(Packing.SBS), tb = Stereo(Packing.TB);
        Packing? stereo = sbs >= .50 && sbs > tb + .20  ? Packing.SBS
                          : tb >= .50 && tb > sbs + .20 ? Packing.TB
                                                        : null;
        if (!stereo.HasValue && !hint.Layout.HasValue)
        {
            bool horizontal = PhotographicStereo(Packing.SBS);
            bool vertical = PhotographicStereo(Packing.TB);
            if (horizontal != vertical) stereo = horizontal ? Packing.SBS : Packing.TB;
        }
        bool Circles(Packing l)
        {
            double a = packedAspect * (l == Packing.SBS ? .5 : l == Packing.TB ? 2 : 1);
            return Lens(Eye(l, 0), a) && (l == Packing.Mono || Lens(Eye(l, 1), a));
        }
        if (hint.View == Projection.Fisheye360 && hint.Layout == null)
        {
            bool horizontal = Circles(Packing.SBS), vertical = Circles(Packing.TB);
            if (horizontal != vertical)
                return new(hint.View, horizontal ? Packing.SBS : Packing.TB,
                           "opposed circular apertures");
            return new(hint.View, null, "ambiguous lens packing");
        }
        Packing? selected = hint.Layout ?? stereo;
        if (selected == null)
        {
            if (Circles(Packing.SBS) || Circles(Packing.TB))
                return new(hint.View, null, "unverified dual circles");
            if (Circles(Packing.Mono))
                return new(hint.View ?? Projection.Fisheye, Packing.Mono, "single circular aperture");
            var spherical = Spherical(Eye(Packing.Mono, 0), packedAspect);
            if (spherical != null)
                return new(hint.View ?? spherical, Packing.Mono, "polar convergence and aspect");
            // Ordinary planar video is the safe default. Retry when projection or packing
            // cannot be established from positive evidence, retaining all filename hints.
            return new(hint.View, null, "no distinct stereo or lens evidence");
        }
        var layout = selected.Value;
        if (hint.View != null)
            return new(hint.View, layout, "named projection and eye correspondence");
        if (Circles(layout))
            return new(Projection.Fisheye, layout, "circular aperture and eye geometry");
        double aspect = packedAspect * (layout == Packing.SBS ? .5 : layout == Packing.TB ? 2 : 1);
        var view = Spherical(Eye(layout, 0), aspect);
        if (view != null)
            return new(view, layout, "polar convergence and eye geometry");
        if (layout == Packing.SBS && aspect is >= .90 and <= 1.10)
            return new(Projection.VR180, layout, "SBS with square eyes");
        return new(null, layout, "packing only");
    }
}
