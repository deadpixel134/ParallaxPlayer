#if DEBUG
using System.Diagnostics;
using System.Text.Json;
using StereoKit;

namespace ParallaxPlayer;

// Opt-in simulator instrumentation. It submits rays through the same hit test
// as an XR controller and sends keyboard events through StereoKit's local queue.
internal sealed partial class Panel
{
    sealed record ProbeCue(string Kind, string Value = "", float Fraction = .5f, int Frames = 1);
    sealed record ProbePlan(string Browser, string Output, ProbeCue[] Cues);

    readonly Stopwatch probeClock = Stopwatch.StartNew();
    ProbePlan? probe;
    bool probeInitialized;
    bool releaseTrigger;
    Ray? releaseRay;
    bool releaseLeft;
    int probeIndex, cueFrames, keyPhase;
    int retryGeneration;
    string retryPath = "";
    Key key;
    double cueDeadline;

    void StartProbe()
    {
        if (probeInitialized) return;
        probeInitialized = true;
        string? path = Environment.GetEnvironmentVariable("PARALLAX_PANEL_PROBE");
        if (path is null) return;
        if (Backend.XRType != BackendXRType.Simulator ||
            !Environment.GetCommandLineArgs().Contains("--simulator", StringComparer.Ordinal))
            throw new InvalidOperationException("Panel probe needs explicit simulator mode.");
        probe = JsonSerializer.Deserialize<ProbePlan>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Panel probe plan is empty.");
        if (probe.Cues.Length == 0 || probe.Cues[^1].Kind != "pass")
            throw new InvalidDataException("Panel probe plan must end with a pass cue.");
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        cueDeadline = probeClock.Elapsed.TotalSeconds + 15;
    }

    string? ProbeBrowser(string? location) => probe?.Browser ?? location;

    Vec2 queueStart, queueFixed;
    int queueRowsBefore;
    Matrix flatStart;
    double resizeStartTime;

    Vec3[] moveOrigins = [];
    static readonly string[] MovableWindows = ["flat","explorer","queue","transport"];
    float[] curveBefore = [];
    Ray moveStart, moveEnd;
    Matrix autoRotation, manualRotation;
    static Quat ProbeWrist(int frame) => frame < 3 ? Quat.FromAngles(12, -7, 15) : Quat.FromAngles(-8, 18, 32);

    Matrix ProbePanel(PlayerSession player, string name) => name switch
    {
        "flat" => player.FlatProbeTransform,
        "queue" => surface.ProbePlane(true),
        "explorer" => surface.ProbePlane(false),
        _ => (hasSecondaryTransport ? secondaryTransport : surface).ProbePlane(false)
    };

    Vec3[] MoveCenters(PlayerSession player) =>
    [
        player.FlatProbeTransform.Translation,
        surface.ProbeWorldPoint(surface.BrowserWidth / 2f, surface.ContentHeight / 2f),
        surface.ProbeWorldPoint(surface.QueueX + surface.QueueWidth / 2f, surface.QueueY + surface.QueueHeight / 2f),
        (hasSecondaryTransport ? secondaryTransport : surface).ProbeWorldPoint(460, 283)
    ];

    PanelInput ProbeInput(PanelInput raw, PlayerSession player)
    {
        StartProbe();
        if (probe is null) return raw;
        if (releaseTrigger) return releaseLeft ? new(LeftRay: releaseRay) : new(RightRay: releaseRay);
        var cue = probe.Cues[probeIndex];
        if (cue.Kind is "scroll" or "scroll-until") return new(LibraryY: cue.Fraction);
        if (cue.Kind == "type")
        {
            Input.TextInjectChar(cue.Value);
            return new();
        }
        if (cue.Kind == "key")
        {
            if (keyPhase == 0)
            {
                key = Enum.Parse<Key>(cue.Value);
                Input.KeyInjectPress(key);
            }
            if (keyPhase == 1)
            {
                if (!Input.Key(key).IsJustActive()) throw ProbeFailure(cue, "StereoKit did not report the injected key");
                Input.KeyInjectRelease(key);
                return key switch
                {
                    Key.Tab => new(Panel: raw.Panel),
                    Key.Space => new(Play: raw.Play),
                    Key.R => new(Recenter: raw.Recenter),
                    Key.Left or Key.Right => new(Seek: raw.Seek),
                    Key.Up or Key.Down => new(FocusMove: raw.FocusMove),
                    Key.PageUp or Key.PageDown => new(LibraryPage: raw.LibraryPage),
                    Key.Return => new(Activate: raw.Activate),
                    Key.Esc => new(Back: raw.Back),
                    _ => throw ProbeFailure(cue, "unmapped keyboard test")
                };
            }
        }

        if (cue.Kind == "reset-explorer")
        {
            var ray = surface.ProbeRayAt(surface.BrowserWidth / 2f + WindowMove.ResetX, surface.ContentHeight + 28);
            return new(RightRay: ray, RightTrigger: cueFrames == 1 ? 1 : 0);
        }
        if (cue.Kind is "move" or "rotate" or "curve" or "depth")
        {
            if (cueFrames == 0 || cue.Kind == "rotate" && cueFrames == 8)
            {
                if (cue.Kind == "curve")
                    curveBefore = MovableWindows.Select(name => placements.Get("move-" + name).Curvature).ToArray();
                else
                    moveOrigins = MoveCenters(player);
                if (cue.Value == "flat")
                {
                    Matrix screen = player.FlatProbeTransform;
                    Vec3 start = screen.Transform(new Vec3(0, -.5f - .028f / screen.Scale.y, 0));
                    Vec3 head = player.State.Anchor.position;
                    moveStart = new(head, (start - head).Normalized);
                    moveEnd = new(head, (start + player.State.Anchor.Right * .23f - head).Normalized);
                }
                else
                {
                    var target = cue.Value == "transport" && hasSecondaryTransport ? secondaryTransport : surface;
                    Vec2 grip = cue.Value switch
                    {
                        "explorer" => new(surface.BrowserWidth / 2f, surface.ContentHeight + 28),
                        "queue" => new(surface.QueueX + surface.QueueWidth / 2f, surface.QueueY + surface.QueueHeight + 28),
                        "transport" => new(460, 432),
                        _ => throw ProbeFailure(cue, "unknown window")
                    };
                    moveStart = target.ProbeRayAt(grip.x, grip.y);
                    moveEnd = target.ProbeRayAt(grip.x + 180, grip.y + 75);
                    if (cue.Kind == "rotate" && cueFrames == 8)
                        moveStart.position = target.ProbeWorldPoint(grip.x, grip.y) - moveStart.direction * .04f;
                }
            }
            if (cue.Kind is "curve" or "depth")
            {
                var stick = cue.Kind == "depth" ? new Vec2(0, cue.Fraction) : new Vec2(cue.Fraction, 0);
                var hand = new Controller { stick = stick, pose = Pose.Identity };
                return cue.Value == "queue"
                    ? new(LeftRay:moveStart, LeftTrigger:cueFrames < cue.Frames-1 ? 1 : 0, Left:hand)
                    : new(RightRay:moveStart, RightTrigger:cueFrames < cue.Frames-1 ? 1 : 0, Right:hand);
            }
            if (cue.Kind == "rotate")
            {
                var hand = new Controller { grip = cueFrames is 2 or 3 ? 1 : 0,
                    pose = new Pose(Vec3.Zero, ProbeWrist(cueFrames)) };
                var ray = cueFrames < 5 || cueFrames >= 8 ? moveStart : moveEnd;
                var other = new Controller { grip = cueFrames is 4 or 5 ? 1 : 0, pose = new(Vec3.Zero, ProbeWrist(2)) };
                return new(LeftRay: ray, LeftTrigger: cueFrames is >= 1 and <= 5 or 8 ? 1 : 0, Left: hand, Right: other);
            }
            return new(RightRay: cueFrames < 2 ? moveStart : moveEnd, RightTrigger: cueFrames is 1 or 2 ? 1 : 0);
        }
        if (cue.Kind == "resize-flat")
        {
            if (cueFrames == 0) { flatStart = player.FlatProbeTransform; resizeStartTime = player.State.Media.Position; }
            var curve = new WindowCurve(0,.72f * placements.Get("move-flat").Curvature * flatStart.Scale.x);
            Vec3 end = flatStart.Transform(curve.Bend(cueFrames >= 2 ? new Vec3(-.7f, .6f, 0) : new Vec3(-.5f, .5f, 0)));
            Vec3 head = player.State.Anchor.position;
            return new(LeftRay: new Ray(head, (end - head).Normalized), LeftTrigger: cueFrames is >= 1 and < 12 ? 1 : 0);
        }
        if (cue.Kind == "resize-queue")
        {
            if (cueFrames == 0)
            {
                queueStart = new(surface.QueueX, surface.QueueY);
                queueFixed = queueStart + new Vec2(surface.QueueWidth, surface.QueueHeight);
                queueRowsBefore = QueuePageSize;
            }
            Vec2 point = queueStart + (cueFrames >= 2 ? new Vec2(-104, -160) : Vec2.Zero);
            return new(LeftRay: surface.ProbeRayAt(point.x, point.y, onQueue:true), LeftTrigger: cueFrames is 1 or 2 ? 1 : 0);
        }
        if (cue.Kind == "resize-window")
        {
            Vec2 offset = cueFrames switch
            {
                < 3 => new(-24, 14),  // bottom edge
                <= 6 => new(14, -24), // right edge
                <= 8 => Vec2.Zero,
                < 14 => new(208, 152),
                _ => new(240, 152)    // release beyond the last preview
            };
            var ray = cueFrames < 3 ? surface.ProbeRayAt(0, 0)
                : surface.ProbeRayAt(1400 + offset.x, PanelSurface.TableHeight + offset.y);
            return new(RightRay: ray, RightTrigger: cueFrames is >= 8 and <= 13 ? 1 : 0);
        }
        if (cue.Kind is "group-drag" or "drag-away")
        {
            Ray? pointer = cueFrames == 0 ? surface.ProbeRay(cue.Value, .5f)
                : surface.ProbeDropRay(cue.Kind == "group-drag");
            releaseRay = pointer ?? throw ProbeFailure(cue, "queue target unavailable");
            releaseLeft = false;
            return new(RightRay: releaseRay, RightTrigger: 1);
        }
        if (cue.Kind is "click" or "left-click" or "hover" or "capture-hover" or "drag" or "drag-preview")
        {
            float fraction = cue.Kind is "drag" or "drag-preview" && cueFrames == 0 ? .2f : cue.Fraction;
            if ((surface.ProbeRay(cue.Value, fraction) ??
                (hasSecondaryTransport ? secondaryTransport.ProbeRay(cue.Value, fraction) : null)) is not { } ray)
                throw ProbeFailure(cue, "target was absent in the previous rendered frame");
            releaseRay = ray;
            releaseLeft = cue.Kind == "left-click";
            return cue.Kind == "left-click" ? new(LeftRay: ray, LeftTrigger: 1)
                : new(RightRay: ray, RightTrigger: cue.Kind is "click" or "drag" or "drag-preview" ? 1 : 0);
        }

        if (cue.Kind == "direct")
            return cue.Value switch
            {
                "A" => new(Play: true),
                "B" => new(Panel: true),
                "X" => new(Recenter: true),
                "Y" => new(Compare: true),
                "menu" => new(Menu: true),
                "wake-left" => new(LeftTrigger: 1),
                "wake-right" => new(RightTrigger: 1),
                "stick-left" => new(Stick: PanelInput.SeekAxis(.9f, true)),
                "stick-right" => new(Stick: PanelInput.SeekAxis(-.9f, true)),
                _ => throw ProbeFailure(cue, "unknown direct control")
            };

        return new();
    }

    void ProbeFrame(PlayerSession player, bool visible)
    {
        if (probe is null) return;
        if (releaseTrigger)
        {
            releaseTrigger = false;
            return;
        }
        var cue = probe.Cues[probeIndex];
        var state = player.State;
        var media = state.Media;
        var listing = player.Library.Snapshot;
        if (probeClock.Elapsed.TotalSeconds > cueDeadline)
            throw ProbeFailure(cue, $"timeout (page={page}, visible={visible}, status={media.Status})");

        switch (cue.Kind)
        {
            case "reset-explorer":
                if (cueFrames >= 2 && placements.Get("move-explorer") != default)
                    throw ProbeFailure(cue,"reset did not restore the explorer placement");
                break;
            case "curve":
                if (cueFrames == cue.Frames-1)
                {
                    for (int i=0;i<MovableWindows.Length;i++)
                        if (MovableWindows[i] != cue.Value && placements.Get("move-" + MovableWindows[i]).Curvature != curveBefore[i])
                            throw ProbeFailure(cue, $"curvature changed on {MovableWindows[i]}");
                    float amount = placements.Get("move-" + cue.Value).Curvature;
                    if (cue.Fraction > 0 ? amount <= .05f : amount > .001f)
                        throw ProbeFailure(cue, $"unexpected saved curvature {amount}");
                }
                break;
            case "depth":
                if (cueFrames == cue.Frames - 1)
                {
                    var positions = MoveCenters(player);
                    int target = Array.IndexOf(MovableWindows, cue.Value);
                    var radial = (moveOrigins[target] - Input.Head.position).Normalized;
                    var delta = positions[target] - moveOrigins[target];
                    if (Vec3.Dot(delta, radial) * Math.Sign(cue.Fraction) < .025f ||
                        placements.Get("move-" + cue.Value).Angle is null)
                        throw ProbeFailure(cue, $"window did not travel and save depth ({delta})");
                    for (int i = 0; i < positions.Length; i++)
                        if (i != target && (i == 0 || hasSecondaryTransport || i == 3 && visible) &&
                            (positions[i] - moveOrigins[i]).Magnitude > .004f)
                            throw ProbeFailure(cue, $"unexpected movement of {MovableWindows[i]}");
                }
                break;
            case "curve-photo":
                var screen = player.FlatProbeTransform;
                var eye = screen.Translation + state.Anchor.Right*2.8f + state.Anchor.Up*.75f - state.Anchor.Forward*3.5f;
                Renderer.Screenshot(Path.Combine(probe.Output,cue.Value), 95,
                    new Pose(eye,Quat.LookDir(screen.Translation-eye)), 1280,720,61);
                break;
            case "rotate":
                var panel = ProbePanel(player, cue.Value);
                var actual = Matrix.R(panel.Rotation);
                bool Same(Matrix a, Matrix b) => (a.Transform(Vec3.Up) - b.Transform(Vec3.Up)).Magnitude < .001f &&
                    (a.Transform(Vec3.Right) - b.Transform(Vec3.Right)).Magnitude < .001f;
                if (cueFrames is 1 or 8)
                {
                    autoRotation = actual;
                    int index = Array.IndexOf(new[] { "flat", "explorer", "queue", "transport" }, cue.Value);
                    var towardsHead = (Input.Head.position - MoveCenters(player)[index]).Normalized;
                    if (Vec3.Dot(actual.Transform(-Vec3.Forward), towardsHead) < .999f)
                        throw ProbeFailure(cue, $"window did not face the headset on frame {cueFrames}, dot={Vec3.Dot(actual.Transform(-Vec3.Forward), towardsHead)}, captured={surface.MovingWith(1)}, dock={secondaryTransport.MovingWith(1)}, flat={player.FlatMoveSource}");
                }
                if (cueFrames == 2 && !Same(actual, autoRotation)) throw ProbeFailure(cue, "grip press changed the angle");
                if (cueFrames == 3)
                {
                    manualRotation = autoRotation * Matrix.R(ProbeWrist(2)).Inverse * Matrix.R(ProbeWrist(3));
                    if (!Same(actual, manualRotation)) throw ProbeFailure(cue, "incorrect wrist rotation delta");
                }
                if (cueFrames is >= 4 and <= 7 && !Same(actual, manualRotation)) throw ProbeFailure(cue, "manual angle was lost");
                break;
            case "move":
                int moved = Array.IndexOf(new[] { "flat", "explorer", "queue", "transport" }, cue.Value);
                var centers = MoveCenters(player);
                for (int i = 0; i < centers.Length; i++)
                {
                    if (i is 1 or 2 && (!hasSecondaryTransport || !visible) || i == 3 && !visible) continue;
                    float delta = (centers[i] - moveOrigins[i]).Magnitude;
                    if (i == moved && cueFrames >= 2 ? delta < .10f : delta > .004f)
                        throw ProbeFailure(cue, $"unexpected displacement of window {i}: {delta}");
                }
                break;
            case "resize-flat":
                var flat = player.FlatProbeTransform;
                Vec3 fixedCorner = new(.5f, -.5f, 0);
                Vec3 Fixed(Matrix display) => display.Transform(new WindowCurve(0,
                    .72f * placements.Get("move-flat").Curvature * display.Scale.x).Bend(fixedCorner));
                if (visible || (Fixed(flat) - Fixed(flatStart)).Magnitude > .001f ||
                    MathF.Abs(flat.Scale.x / flat.Scale.y - flatStart.Scale.x / flatStart.Scale.y) > .001f ||
                    cueFrames is >= 1 and < 12 && (!player.FlatCaptured || (flat.Scale - flatStart.Scale).Magnitude > .001f) ||
                    cueFrames == 12 && (player.FlatCaptured || flat.Scale.x <= flatStart.Scale.x || media.Position <= resizeStartTime))
                    throw ProbeFailure(cue, "flat movie geometry, playback or trigger capture changed unexpectedly");
                if (cueFrames is 0 or 1 or 11 or 12)
                    Renderer.Screenshot(Path.Combine(probe.Output, cueFrames switch { 0 => "flat-hover.png", 1 => "flat-grab.png", 11 => "flat-drag.png", _ => "flat-applied.png" }),
                        95, state.Anchor, 1600, 1040, 75);
                break;
            case "resize-queue":
                if (cueFrames is 1 or 2 && (!surface.Resizing || QueuePageSize != queueRowsBefore) ||
                    cueFrames == 3 && (surface.Resizing || QueuePageSize != queueRowsBefore + 2 ||
                        surface.QueueWidth != 574 || surface.QueueY + surface.QueueHeight != queueFixed.y))
                    throw ProbeFailure(cue, $"queue resize frame {cueFrames}: captured={surface.Resizing}, width={surface.QueueWidth}, bottom={surface.QueueY+surface.QueueHeight}, rows={QueuePageSize}");
                break;
            case "resize-window":
                if (cueFrames == 0 && !surface.FolderHighlighted ||
                    cueFrames is >= 8 and <= 13 && (!surface.Resizing || surface.BrowserWidth != 1400 || surface.ContentHeight != PanelSurface.TableHeight) ||
                    cueFrames == 14 && (surface.Resizing || surface.BrowserWidth != 1608 || surface.ContentHeight != PanelSurface.TableHeight + 152))
                    throw ProbeFailure(cue, "unexpected corner hover, capture, or committed bounds");
                if (cueFrames is 2 or 6 or 8 or 13 or 14)
                    Renderer.Screenshot(Path.Combine(probe.Output, cueFrames switch { 2 => "resize-hover-top-left.png", 6 => "resize-hover-bottom-right.png", 8 => "resize-grab.png", 13 => "resize-drag.png", _ => "resize-applied.png" }),
                        95, state.Anchor, 1600, 1040, 75);
                break;
            case "key":
                if (++keyPhase < 3) return;
                keyPhase = 0;
                break;
            case "click":
            case "left-click":
            case "hover":
            case "drag":
            case "drag-preview":
                if (!visible || !ProbePointed(cue.Value))
                    throw ProbeFailure(cue, "ray did not hit the requested control");
                if (cue.Kind == "drag-preview" && cueFrames == 2)
                {
                    if (Math.Abs(media.Position - media.Duration * cue.Fraction) < .5)
                        throw ProbeFailure(cue, "seeking occurred before trigger release");
                    Renderer.Screenshot(Path.Combine(probe.Output, "27-seek-preview.png"), state.Anchor, 1200, 900, 60);
                }
                break;
            case "group-drag":
            case "drag-away":
                if (cueFrames == 3 && surface.ProbeDropActive != (cue.Kind == "group-drag"))
                    throw ProbeFailure(cue, "wrong destination highlight");
                if (cueFrames == 4 && cue.Kind == "group-drag")
                    Renderer.Screenshot(Path.Combine(probe.Output, "32-queue-drop.png"), state.Anchor, 1500, 1000, 75);
                break;
            case "wait":
                var value = cue.Value.Split('=', 2);
                bool ok = value[0] switch
                {
                    "page" => visible && page.ToString() == value[1],
                    "focus" => visible && (surface.ProbeFocus ?? "none") == value[1],
                    "visible" => visible == bool.Parse(value[1]),
                    "hint" => hintVisible == bool.Parse(value[1]),
                    "wake-ready" => Time.TotalUnscaled >= wakeNotBefore,
                    "status" => media.Status == value[1],
                    "retry" => media.Generation > retryGeneration && media.Path == retryPath && media.Status == "Error",
                    "reopened" => media.Generation > retryGeneration && media.Loaded,
                    "paused" => media.Loaded && media.Paused == bool.Parse(value[1]),
                    "file" => media.Loaded && Path.GetFileName(media.Path) == value[1],
                    "projection" => state.Projection.ToString() == value[1],
                    "fov" or "lens-fov" => Math.Abs(state.FisheyeFov - double.Parse(value[1],
                        System.Globalization.CultureInfo.InvariantCulture)) < .01,
                    "format-status" => state.FormatStatus == value[1],
                    "layout" => state.Layout.ToString() == value[1],
                    "swap" => state.Swap == bool.Parse(value[1]),
                    "audio" => media.Audio == value[1],
                    "subtitle" => media.Subtitle == value[1],
                    "seek" => media.Loaded && Math.Abs(media.Position - media.Duration * double.Parse(value[1],
                        System.Globalization.CultureInfo.InvariantCulture)) < .3,
                    "comfort" => state.ComfortEnabled == bool.Parse(value[1]),
                    "comfort-output" => ComfortOutputIsCorrected(state) == bool.Parse(value[1]),
                    "mute" => media.Muted == bool.Parse(value[1]),
                    "volume" => Math.Abs(media.Volume - int.Parse(value[1])) < 1,
                    "speed" => Math.Abs(media.Speed - double.Parse(value[1],
                        System.Globalization.CultureInfo.InvariantCulture)) < .01,
                    "library-tab" => libraryTab.ToString() == value[1],
                    "focused-file" => focusedFile == value[1],
                    "favorites" => player.History.FavoriteFolders.Count > 0 == bool.Parse(value[1]),
                    "date-sort" => (listing.Sort == new FolderSort(FolderSortKey.Modified, Descending: true)) == bool.Parse(value[1]),
                    "selected-file" => Path.GetFileName(listing.FocusedPath) == value[1],
                    "position" => media.Position > double.Parse(value[1], System.Globalization.CultureInfo.InvariantCulture),
                    "caption" => !string.IsNullOrWhiteSpace(media.Caption),
                    "caption-distance" => Math.Abs(state.CaptionDistance - double.Parse(value[1],
                        System.Globalization.CultureInfo.InvariantCulture)) < .01,
                    "browser" => !listing.Loading && (value[1] switch
                    {
                        "drives" => listing.Folder.Length == 0 && listing.Entries.Count > 0,
                        "empty" => listing.Folder.Length > 0 && listing.Error is null && listing.Entries.Count == 0,
                        "listing" => listing.Error is null && listing.Entries.Count > 0,
                        "page-1" => visibleLibraryPage == 1,
                        "page-2" => visibleLibraryPage == 2,
                        _ => throw ProbeFailure(cue, "unknown browser state")
                    }),
                    "has-file" => listing.Entries.Any(entry => entry.Name == value[1]),
                    "lacks-file" => !listing.Loading && listing.Entries.All(entry => entry.Name != value[1]),
                    "folder" => !listing.Loading && Path.GetFileName(listing.Folder) == value[1],
                    "selected-count" => listing.SelectedPaths.Count == int.Parse(value[1]),
                    "visible-rows" => visibleLibraryRows.Count == int.Parse(value[1]),
                    "first-row" => visibleLibraryRows.FirstOrDefault()?.Name == value[1],
                    "folder-size" => page == Page.Files && $"{surface.BrowserWidth}x{surface.ContentHeight}" == value[1],
                    "queue-size" => page == Page.Files && !focusedBrowser && $"{surface.QueueWidth}x{surface.QueueHeight}" == value[1],
                    "expanded" => focusedBrowser == bool.Parse(value[1]),
                    "queue-order" => player.Library.Playlists.Current.Select(entry => Path.GetFileName(entry.Path))
                        .SequenceEqual(value[1].Split('|')),
                    "queue-count" => player.Library.Playlists.Current.Count == int.Parse(value[1]),
                    "saved" => player.Library.Playlists.Saved.Contains(value[1]),
                    "playlist-name" => playlistName == value[1],
                    "missing-path" => !Path.Exists(Path.Combine(probe.Browser, value[1])),
                    "present-path" => Path.Exists(Path.Combine(probe.Browser, value[1])),
                    "trash-refused" => trashWork is null && libraryStatus.Contains("실패 또는 취소", StringComparison.Ordinal),
                    _ => throw ProbeFailure(cue, "unknown assertion")
                };
                if (!ok) return;
                break;
            case "capture":
            case "capture-display":
            case "capture-small":
            case "capture-fixed":
            case "capture-wide":
            case "capture-video":
            case "capture-rear":
                var destination = Path.Combine(probe.Output, cue.Value);
                bool video = cue.Kind is "capture-video" or "capture-rear";
                if (video && visible) throw ProbeFailure(cue, "panel covers the video");
                bool wide = cue.Kind == "capture-wide";
                bool fixedCamera = video || wide || cue.Kind == "capture-fixed";
                var camera = fixedCamera ? state.Anchor : Input.Head;
                if (cue.Kind == "capture-rear") camera.orientation = Quat.FromAngles(0, 180, 0) * camera.orientation;
                bool displaySize = cue.Kind == "capture-display";
                bool smaller = cue.Kind == "capture-small";
                Renderer.Screenshot(destination, 94, camera, displaySize ? SK.System.displayWidth : smaller ? 960 : wide ? 1500 : 1200,
                    displaySize ? SK.System.displayHeight : smaller ? 720 : wide ? 1000 : 900, wide ? 75 : fixedCamera ? 60 : 45);
                break;
            case "capture-hover":
                if (!visible || !ProbePointed(cue.Value))
                    throw ProbeFailure(cue, "ray did not hit the requested control");
                Renderer.Screenshot(Path.Combine(probe.Output, "hover-" + cue.Value + ".png"), Input.Head, 1200, 900, 45);
                break;
            case "scroll-until":
                if (visibleLibraryRows.FirstOrDefault()?.Name != cue.Value) return;
                break;
            case "scroll":
            case "idle":
            case "type":
            case "direct": break;
            case "remember-error":
                if (media.Status != "Error") throw ProbeFailure(cue, "no error to remember");
                retryGeneration = media.Generation;
                retryPath = media.Path;
                break;
            case "create-folder-item":
                using (File.Open(Path.Combine(probe.Browser, "00 비어 있는 폴더", "새 파일.mp4"), FileMode.CreateNew)) { }
                break;
            case "change-source":
                player.Execute("open", Path.Combine(probe.Browser, "07 Second Folder", cue.Value));
                break;
            case "reopen-source":
                retryGeneration = media.Generation;
                player.Execute("open", media.Path);
                break;
            case "change-selection":
                player.Library.ToggleSelection(Path.Combine(probe.Browser, cue.Value));
                break;
            case "head-yaw":
                Renderer.CameraRoot = Matrix.TR(Vec3.Zero, Quat.FromAngles(0,
                    float.Parse(cue.Value, System.Globalization.CultureInfo.InvariantCulture), 0));
                break;
            case "pass":
                Console.WriteLine($"PANEL PROBE PASS ({probe.Cues.Length} cues)");
                SK.Quit();
                return;
            default: throw ProbeFailure(cue, "unknown cue");
        }

        if (++cueFrames < cue.Frames) return;
        releaseTrigger = cue.Kind is "click" or "left-click" or "drag" or "drag-preview" or "group-drag" or "drag-away";
        Console.WriteLine($"PANEL PROBE {probeIndex + 1}: {cue.Kind} {cue.Value}");
        probeIndex++;
        cueFrames = 0;
        cueDeadline = probeClock.Elapsed.TotalSeconds + 15;
    }

    InvalidOperationException ProbeFailure(ProbeCue cue, string message) =>
        new($"Panel probe cue {probeIndex + 1} ({cue.Kind} {cue.Value}): {message}");

    bool ProbePointed(string id) => surface.ProbePointed(id) ||
        hasSecondaryTransport && secondaryTransport.ProbePointed(id);
}
#endif
