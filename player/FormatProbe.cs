using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ParallaxPlayer;

internal static unsafe class FormatProbe
{
    const int Width = 320, Height = 192;
    static readonly SemaphoreSlim decoderSlot = new(1);
    [StructLayout(LayoutKind.Sequential)]
    struct Node
    {
        public nint Value;
        public int Format;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct NodeList
    {
        public int Count;
        public Node *Values;
        public nint *Keys;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Bytes
    {
        public byte *Pointer;
        public nuint Size;
    }
    [DllImport(Mpv.Dll)]
    static extern int mpv_command_ret(nint core, nint *args, out Node result);
    [DllImport(Mpv.Dll)]
    static extern void mpv_free_node_contents(ref Node result);

    static byte[] Thumbnail(nint core)
    {
        nint *args = stackalloc nint[4];
        args[0] = Marshal.StringToCoTaskMemUTF8("screenshot-raw");
        args[1] = Marshal.StringToCoTaskMemUTF8("video");
        args[2] = Marshal.StringToCoTaskMemUTF8("bgr0");
        args[3] = 0;
        try
        {
            Mpv.Check(mpv_command_ret(core, args, out var node));
            try
            {
                if (node.Format != 8)
                    throw new InvalidDataException("Missing screenshot map");
                var list = (NodeList *)node.Value;
                int w = 0, h = 0, stride = 0;
                Bytes *bytes = null;
                for (int i = 0; i < list->Count; i++)
                {
                    Node v = list->Values[i];
                    switch (Marshal.PtrToStringUTF8(list->Keys[i]))
                    {
                    case "w" when v.Format == 4:
                        w = (int)v.Value;
                        break;
                    case "h" when v.Format == 4:
                        h = (int)v.Value;
                        break;
                    case "stride" when v.Format == 4:
                        stride = (int)v.Value;
                        break;
                    case "data" when v.Format == 9:
                        bytes = (Bytes *)v.Value;
                        break;
                    }
                }
                if (w != Width || h != Height || bytes == null || stride < 4 * w ||
                    bytes->Size < (nuint)((long)(h - 1) * stride + w * 4))
                    throw new InvalidDataException("Unexpected thumbnail layout");
                var gray = new byte[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        var pixel = bytes->Pointer + y * stride + 4 * x;
                        gray[y * w + x] = (byte)((29 * pixel[0] + 150 * pixel[1] + 77 * pixel[2]) >> 8);
                    }
                return gray;
            }
            finally
            {
                mpv_free_node_contents(ref node);
            }
        }
        finally
        {
            for (int i = 0; i < 3; i++)
                Marshal.FreeCoTaskMem(args[i]);
        }
    }

    // Partial Fisher-Yates without replacement. Production uses OS-seeded Random.Shared.
    internal static IEnumerable<double> Points(double duration, double fps, Random random)
    {
        if (!double.IsFinite(duration) || duration <= 0)
            yield break;
        if (!double.IsFinite(fps) || fps <= 0)
            fps = 30;
        long count = (long)Math.Clamp(Math.Ceiling(duration * fps - .0005), 1, 1L << 40);
        var remap = new Dictionary<long, long>();
        for (int attempt = 0; attempt < Math.Min(3, count); attempt++)
        {
            long remaining = count - attempt;
            long chosen = random.NextInt64(remaining), frame = remap.GetValueOrDefault(chosen, chosen);
            remap[chosen] = remap.GetValueOrDefault(remaining - 1, remaining - 1);
            yield return Math.Min(frame / fps, Math.Max(0, duration - .000001));
        }
    }
    internal static FormatDecision Inspect(string file, MediaState media, FormatHint hint, Random random,
                                           Action<string, object> log, CancellationToken cancel, int timeoutMs)
    {
        decoderSlot.Wait(cancel);
        nint core = 0;
        var total = Stopwatch.StartNew();
        bool unsupported = false;
        try
        {
            var container = ProjectionMetadata.Read(file,cancel);
            unsupported = hint.View == null && container.Unsupported;
            hint =
                hint with { View = hint.View ?? container.View, Layout = hint.Layout ?? container.Layout,
                            Swap = hint.Swap ?? (hint.Layout == null || hint.Layout == container.Layout ?
                                   container.Swap : null) };
            hint = hint.WithStereoMetadata(media.StereoMetadata);
            if (container.View.HasValue || container.Layout.HasValue)
                log("format-container", new { media.Generation, view = container.View?.ToString(),
                                              layout = container.Layout?.ToString() });
            cancel.ThrowIfCancellationRequested();
            core = Mpv.mpv_create();
            if (core == 0)
                throw new InvalidOperationException("No format decoder");
            foreach (var (key, value) in new(string, string)[] {
                         ("config", "no"), ("load-scripts", "no"), ("vo", "null"), ("audio", "no"),
                         ("sid", "no"), ("sub-auto", "no"), ("osd-level", "0"), ("hwdec", "no"),
                         ("vd-lavc-threads", "2"), ("hr-seek", "no"), ("keep-open", "always"), ("pause", "yes"),
#if ANDROID
                         // mpv's native format filter uses the packaged libswscale directly.
                         ("sws-scaler", "area"),
                         ("vf", $"format=convert=yes:force-scaler=sws:w={Width}:h={Height}:dw={Width}:dh={Height}")
#else
                         ("vf", $"lavfi=[scale={Width}:{Height}:flags=area,setsar=1]")
#endif
                     })
                Mpv.Check(Mpv.mpv_set_option_string(core, key, value));
            Mpv.Check(Mpv.mpv_initialize(core));
            var seen = new HashSet<long>();
            var layoutVotes = new List<Packing>();
            var priorFrames = new List<byte[]>(2);
            bool ambiguousLensPair = false;
            int attempt = 0;
            foreach (double requested in Points(media.Duration, media.FrameRate, random))
            {
                cancel.ThrowIfCancellationRequested();
                attempt++;
                var timer = Stopwatch.StartNew();
                if (attempt == 1)
                    Mpv.Command(core, "loadfile", file, "replace", "-1",
                                "start=" + Mpv.Seconds(requested));
                else
                    Mpv.Command(core, "seek", Mpv.Seconds(requested), "absolute+exact");
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    var ev = Mpv.mpv_wait_event(core, .025);
                    if (ev->Id == 7)
                        throw new InvalidDataException("Probe decoder reached end of file");
                    if (timer.Elapsed.TotalMilliseconds >= timeoutMs)
                        throw new InvalidDataException("Probe decoder timed out");
                    if (ev->Id == 21)
                        break; // MPV_EVENT_PLAYBACK_RESTART after this exact seek
                }
                double videoPts = Mpv.Number(core, "video-pts", double.NaN);
                double pts =
                    double.IsFinite(videoPts) ? videoPts : Mpv.Number(core, "time-pos", requested);
                if (!seen.Add((long)Math.Round(pts * 1e6)))
                {
                    log("format-repeat", new { media.Generation, attempt, requested, pts });
                    continue;
                }
                var image = Thumbnail(core);
                double decodeMs = timer.Elapsed.TotalMilliseconds;
                hint = hint.WithStereoMetadata(Mpv.Get(core, "video-params/stereo-in"));
                var decision = new FormatDecision(null, null, "held image");
                if (!priorFrames.Any(previous => image.AsSpan().SequenceEqual(previous)))
                {
                    double aspect =
                        media.PackedAspect > 0 ? media.PackedAspect : (double)media.Width / media.Height;
                    // Record what the thumbnail shows even when metadata already fixes the projection.
                    var imageHint = hint.Complete || unsupported ? hint with { View = null } : hint;
                    decision = new FormatImage(image, Width, Height, aspect).Classify(imageHint);
                    priorFrames.Add(image);
                }
                ambiguousLensPair |=
                    decision.Evidence is "unverified dual circles" or "ambiguous lens packing";
                log("format-point",
                    new { media.Generation, attempt, requested, pts,
                          clock = double.IsFinite(videoPts) ? "video-pts" : "time-pos", decodeMs,
                          classifyMs = timer.Elapsed.TotalMilliseconds - decodeMs,
                          view = decision.View?.ToString(), layout = decision.Layout?.ToString(),
                          decision.Evidence });
                if (unsupported || hint.Complete)
                    return new(hint.View, hint.Layout, unsupported ? "unsupported projection" : "container",
                               hint.Swap);
                if (decision.Decided)
                    return decision with { Swap = hint.Swap };
                if (decision.Layout.HasValue)
                    layoutVotes.Add(decision.Layout.Value);
            }
            if (ambiguousLensPair && layoutVotes.Count == 0 && hint.Layout == null)
                return new(Projection.Flat, Packing.Mono, "uncertain");
            var layouts = layoutVotes.Distinct().ToArray();
            return new(hint.View, hint.Layout ?? (layouts.Length == 1 ? layouts[0] : null), "uncertain",
                       hint.Swap);
        }
        catch (Exception ex) when ((ex is IOException or InvalidDataException or InvalidOperationException) &&
                                   (hint.View.HasValue || hint.Layout.HasValue))
        {
            cancel.ThrowIfCancellationRequested();
            log("format-frame-unavailable", new { media.Generation, ex.Message });
            return new(hint.View, hint.Layout, unsupported ? "unsupported projection" :
                       hint.Complete ? "container" : "uncertain", hint.Swap);
        }
        finally
        {
            if (core != 0)
                Mpv.mpv_terminate_destroy(core);
            decoderSlot.Release();
            log("format-probe-finished",
                new { media.Generation, elapsedMs = total.Elapsed.TotalMilliseconds,
                      cancelled = cancel.IsCancellationRequested });
        }
    }
}
