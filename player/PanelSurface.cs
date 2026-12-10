using System.Globalization;
using StereoKit;

namespace ParallaxPlayer;

internal enum PanelTone { Normal, Primary, Selected }
internal enum PanelType { Title, Body, Small, FileDetail, Section }
internal enum TransportIcon { Replay, Play, Pause, Back, Forward, Center, Volume, Mute, Subtitles, Hide }

internal sealed partial class PanelSurface
{
    public const int Width = 920, Height = 565;
    public const float Distance = 1.55f;
    const float TransportDistance = 1.65f;
    const float TransportElevation = -6f;
    public const int LibraryWidth = 1220;
    const int DefaultBrowserWidth = 1400, DefaultQueueWidth = 470, Gutter = 22, RailWidth = 78;
    public int WidthChange => BrowserWidth - DefaultBrowserWidth;
    public int BrowserWidth { get; private set; } = DefaultBrowserWidth;
    public int QueueWidth { get; private set; } = DefaultQueueWidth;
    public int QueueX { get; private set; }
    public int QueueY { get; private set; }
    public int QueueHeight { get; private set; }
    public int NavX { get; private set; }
    public int NavY { get; private set; }
    public int NavWidth { get; private set; }
    public int NavHeight { get; private set; }
    int RailX => BrowserWidth + Gutter;
    readonly WindowResize folderResize, queueResize, navResize;
    readonly WindowResize galleryResize;
    readonly WindowResize transportResize, libraryResize, welcomeResize;
    bool resizeConsumed;
    internal bool Resizing => folderResize.Active || galleryResize.Active || queueResize.Active || navResize.Active ||
        transportResize.Active || libraryResize.Active || welcomeResize.Active;
    public const int LibraryHeight = 752, TableHeight = 924;
    public int ContentHeight { get; private set; } = LibraryHeight;
    const float LibraryScale = 1.58f;
    const int TransportTop = 162, TransportHeight = 242;
    const float Millimeter = .001f;
    static readonly Quat FaceViewer = Quat.FromAngles(0, 180, 0);
    static readonly Color Edge = Rgb(PlayerPalette.Rule);
    static readonly Color Background = Rgb(PlayerPalette.Canvas);
    static readonly Color Footer = Rgb(PlayerPalette.Panel);
    static readonly Color Control = Rgb(PlayerPalette.Control);
    static readonly Color Hover = Rgb(PlayerPalette.Hover);
    static readonly Color Selected = Rgb(PlayerPalette.Selection);
    static readonly Color Primary = Rgb(PlayerPalette.Accent);
    static readonly Color Focus = Rgb(PlayerPalette.AccentLight);
    static readonly Color Ink = Rgb(PlayerPalette.Text);
    static readonly Color Muted = Rgb(PlayerPalette.Muted);
    static readonly Color DarkInk = Rgb(PlayerPalette.OnAccent);
    static readonly Color Warning = Rgb(0xefbba9);
    static readonly Color Disabled = Rgb(PlayerPalette.Disabled);

    readonly Material material = Material.Unlit.Copy();
    readonly TextStyle[] styles;
    readonly Dictionary<(string, int, PanelType, bool), string> shortened = new();
    readonly List<Target> targets = [];
    readonly List<(string Text, Matrix Pose, TextStyle Style, Color Color, TextAlign Align)> labels = [];
    readonly Dictionary<(string,PanelType), (string Text,float Width)[]> curvedLabels = new();

    (string Text,float Width)[] LabelRuns(string text, PanelType type, TextStyle style)
    {
        if (curvedLabels.TryGetValue((text,type), out var runs)) return runs;
        // Short tangent runs follow the surface while keeping neighbouring glyphs together.
        var parts = new List<(string,float)>();
        var starts = StringInfo.ParseCombiningCharacters(text);
        int first = 0;
        for (int i = 1; i <= starts.Length; i++)
        {
            int end = i == starts.Length ? text.Length : starts[i];
            string part = text[starts[first]..end];
            float w = StereoKit.Text.Size(part,style).x / Millimeter;
            if (w < 52 && i < starts.Length) continue;
            parts.Add((part,w));
            first = i;
        }
        if (curvedLabels.Count >= 1024) curvedLabels.Clear();
        return curvedLabels[(text,type)] = parts.ToArray();
    }

    WindowCurve mainCurve, queueCurve, drawingCurve;
    readonly List<CurvedPatch> patches = new();
    int patchIndex;

    void Patch(Box box, int radius, Material mat, float z, Color tint, float uvHeight = 1)
    {
        if (patchIndex == patches.Count) patches.Add(new());
        var center = Local(box.X + box.W*.5f, box.Y + box.H*.5f, z);
        var curve = drawingCurve with { Center = drawingCurve.Center - center.x };
        patches[patchIndex++].Get(box.W*Millimeter, box.H*Millimeter, radius*Millimeter, curve, uvHeight: uvHeight)
            .Draw(mat, Matrix.T(center) * world, tint);
    }

    Vec3 WorldPoint(Vec3 p) => world.Transform(drawingCurve.Bend(p));
    Matrix AtX(float x) => drawingCurve.Tangent(Local(x,0).x) * world;
    WindowCurve CurveAt(float x) => !wings ? mainCurve : x < 0 ? default : x >= QueueX ? queueCurve : mainCurve;
    void SelectWorld(float x) { world = WorldAt(x); drawingCurve = CurveAt(x); }

    Matrix world, mainWorld, queueWorld, navWorld;
    internal bool MovingWith(int hand) => folderResize.MoveSource == hand || galleryResize.MoveSource == hand ||
        transportResize.MoveSource == hand || queueResize.MoveSource == hand;
    string? focus;
    Pointer right, left;
    Ray? mouseRay;
    Vec2? mouse;
    bool mouseClick;
    bool rightHeld, leftHeld, mouseHeld;
    string? dragging;
    Transfer? transfer;
    Vec2 transferStart;
    bool transferMoved;
    Box? dropZone;
    Source dragSource;
    float dragFraction;
    bool compact, expanded, browser, wings;

    readonly record struct Box(int X, int Y, int W, int H)
    {
        public bool Contains(Vec2 point) => point.x >= X && point.x < X + W && point.y >= Y && point.y < Y + H;
    }

    enum Source { Right, Left, Mouse }
    public sealed record Transfer(string Label, Action Drop);
    readonly record struct Target(string Id, Box Box, Action<float> Activate, bool Keyboard, bool Drag, string? Tip,
        Transfer? Transfer);
    readonly record struct Pointer(Ray? Ray, Vec2? Point, bool Click);

    public PanelSurface(WindowPlacements placements)
    {
        folderResize = new(placements, "folder", moveKey: "move-explorer");
        galleryResize = new(placements, "gallery", moveKey: "move-explorer");
        queueResize = new(placements, "queue", moveKey: "move-queue");
        navResize = new(placements, "nav");
        transportResize = new(placements, "transport", moveKey: "move-transport");
        libraryResize = new(placements, "library");
        welcomeResize = new(placements, "welcome");

        material.FaceCull = Cull.None;
#if ANDROID
        var font = Font.FromFile(PlayerFonts.Regular) ?? Default.Font;
        var bold = Font.FromFile(PlayerFonts.Bold) ?? font;
#else
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var font = Font.FromFile(PlayerFonts.Regular, Path.Combine(windows, "malgun.ttf"), Path.Combine(windows, "segoeui.ttf")) ?? Default.Font;
        var bold = Font.FromFile(PlayerFonts.Bold, Path.Combine(windows, "malgunbd.ttf"), Path.Combine(windows, "malgun.ttf")) ?? font;
#endif
        styles =
        [
            TextStyle.FromFont(bold, .035f, Color.White),
            TextStyle.FromFont(font, .025f, Color.White),
            TextStyle.FromFont(font, .020f, Color.White),
            TextStyle.FromFont(font, .019f, Color.White),
            TextStyle.FromFont(bold, .026f, Color.White)
        ];
    }

    public static Pose Anchor(Pose head)
    {
        return new(head.position + head.Forward * Distance + head.Up * .07f, head.orientation);
    }

    public static Pose TransportAnchor(Pose head, bool secondary = false, bool belowLibrary = false)
    {
        float pitch = belowLibrary ? -33.4f : secondary ? -28.5f : TransportElevation;
        Quat rotation = head.orientation * Quat.FromAngles(pitch, 0, 0);
        return new(head.position + (rotation * Vec3.Forward) * TransportDistance, rotation);
    }

    public void Begin(Pose pose, PanelInput input, bool rightClick, bool leftClick, bool transport, bool library = false, bool browsing = false, bool focusBrowser = false, bool detailedList = false, bool guide = false)
    {
        world = pose.ToMatrix();
        compact = transport;
        expanded = library;
        browser = browsing;
        wings = browsing && !focusBrowser;
        ContentHeight = detailedList ? TableHeight : LibraryHeight;
        if (library)
        {
            float scale = focusBrowser ? 2.15f : wings ? 1.52f : LibraryScale;
            int span = browser ? (wings ? DefaultBrowserWidth + 2 * Gutter + RailWidth + DefaultQueueWidth - 317 : DefaultBrowserWidth + Gutter + RailWidth) : LibraryWidth;
            // Align the opening head pose with the same row in every browser layout.
            float anchorRow = browser ? ContentHeight * .4f : LibraryHeight * .5f;
            float offsetY = (anchorRow - Height * .5f) * Millimeter * scale;
            if (!browser) offsetY += .07f;
            float distance = browser ? 2.35f : 2.15f;
            world = Matrix.S(scale, scale, 1) * Matrix.T((Width - span) * Millimeter * scale / 2,
                offsetY, -distance) * world;
        }
        else if (!compact)
            world = Matrix.S(1.32f, 1.32f, 1) * world;
        var plane = Matrix.T(Local(0, 0)) * world;
        bool busy = Resizing;
        resizeConsumed = false;
        WindowRect Resize(WindowResize gesture, WindowRect basis, float minW, float minH, bool uniform = false)
        {
            if (dragging == null && !resizeConsumed && (!busy || gesture.Active))
            {
                resizeConsumed = gesture.Step(basis, plane, input, rightClick, leftClick, minW, minH, compact ? TransportRadius : PanelRadius, uniform);
                gesture.DrawMove(basis, plane);
            }
            return gesture.Bounds(basis);
        }

        if (browser)
        {
            // Growing a wing towards its neighbour pushes the neighbour on release.
            // Its own opposite corner stays in the original world-space position.
            float WingShift() => wings ? navResize.RightShift + queueResize.LeftShift : 0;
            var body = detailedList ? folderResize : galleryResize;
            int baseHeight = ContentHeight;
            var mainBasis = new WindowRect(WingShift(), 0, DefaultBrowserWidth, baseHeight);
            var main = Resize(body, mainBasis, 1180, detailedList ? 540 : 559);
            WindowRect QueueBasis() => new(body.ResizedBounds(mainBasis).X + main.W + 2 * Gutter + RailWidth - queueResize.LeftShift,
                0, DefaultQueueWidth, baseHeight);
            WindowRect NavBasis() => new(body.ResizedBounds(mainBasis).X - 317 - navResize.RightShift, 0, 295, baseHeight);
            if (wings)
            {
                Resize(queueResize, QueueBasis(), 375, baseHeight - 216);
                Resize(navResize, NavBasis(), 284, baseHeight - 16);
                mainBasis = mainBasis with { X = WingShift() };
                main = body.Bounds(mainBasis);
            }
            var queue = queueResize.Bounds(QueueBasis());
            var nav = navResize.Bounds(NavBasis());
            BrowserWidth = (int)main.W;
            ContentHeight = (int)main.H;
            // Give each wing a disjoint range of UI coordinates even when its physical window overlaps another.
            QueueX = BrowserWidth + 2 * Gutter + RailWidth; QueueY = (int)queue.Y;
            QueueWidth = (int)queue.W; QueueHeight = (int)queue.H;
            NavX = -(int)nav.W - Gutter; NavY = (int)nav.Y;
            NavWidth = (int)nav.W; NavHeight = (int)nav.H;
            Matrix Layout(WindowRect rect, int x, int y, Matrix placed) =>
                Matrix.T(-Local(x, y)) * Matrix.T(rect.X * Millimeter, -rect.Y * Millimeter, 0) * placed;
            world = Layout(main, 0, 0, body.PlacedPlane(mainBasis, plane));
            queueWorld = Layout(queue, QueueX, QueueY, queueResize.PlacedPlane(QueueBasis(), plane));
            mainCurve = WindowCurve.For(Local(main.W/2,0).x, main.W*Millimeter, body.Curvature);
            queueCurve = WindowCurve.For(Local(QueueX + queue.W/2,0).x, queue.W*Millimeter, queueResize.Curvature);
            navWorld = Layout(nav, NavX, NavY, plane);
        }
        else if (!guide)
        {
            var basis = new WindowRect(0, compact ? TransportTop : 0, expanded ? LibraryWidth : Width,
                compact ? TransportHeight : expanded ? ContentHeight : Height);
            var gesture = compact ? transportResize : expanded ? libraryResize : welcomeResize;
            var rect = Resize(gesture, basis, basis.W * .5f, basis.H * .5f, true);
            var curve = WindowCurve.For(Local(basis.X+basis.W/2,0).x, basis.W*Millimeter, gesture.Curvature);
            mainCurve = curve with { K = curve.K * rect.W / basis.W };
            var origin = Local(basis.X, basis.Y);
            world = Matrix.T(-origin) * Matrix.S(rect.W / basis.W, rect.H / basis.H, 1) *
                Matrix.T(rect.X * Millimeter, -rect.Y * Millimeter, 0) * gesture.PlacedPlane(basis, plane);
        }
        if (guide) mainCurve = default;
        mainWorld = world;
        drawingCurve = mainCurve;
        patchIndex = 0;
        targets.Clear();
        dropZone = null;
        right = new(input.RightRay, ProjectVisible(input.RightRay), rightClick);
        left = new(input.LeftRay, ProjectVisible(input.LeftRay), leftClick);
        mouse = ProjectVisible(input.MouseRay);
        mouseRay = input.MouseRay;
        mouseClick = input.MouseClick;
        rightHeld = input.RightTrigger >= .35f;
        leftHeld = input.LeftTrigger >= .35f;
        mouseHeld = input.MouseHeld;

        if (compact)
        {
            Round(new(0, TransportTop, Width, TransportHeight), TransportRadius, Background, .001f);
            return;
        }
        int panelHeight = expanded ? ContentHeight : Height;
        int panelWidth = browser ? BrowserWidth : expanded ? LibraryWidth : Width;
        Round(new(0, 0, panelWidth, panelHeight), PanelRadius, Background, .001f);
        if (!browser) Rule(35, 86, panelWidth - 70);
    }

    public void Hint(Pose pose, string label)
    {
        world = pose.ToMatrix();
        drawingCurve = default;
        // Away from the caption band and outside the central picture.
        Block(new(810, 400, 400, 55), Background);
        Label(label, 1010, 427, 374, PanelType.Small, Ink, TextAlign.Center);
    }

    static Vec3 Local(float x, float y, float z = 0) => new((x - Width / 2f) * Millimeter, (Height / 2f - y) * Millimeter, z);

    Matrix WorldAt(float x) => !wings ? mainWorld : x < 0 ? navWorld : x >= QueueX ? queueWorld : mainWorld;

    Vec2? ProjectVisible(Ray? ray)
    {
        var main = Project(ray, mainWorld.Inverse, mainCurve);
        if (!wings || ray is not {} pointer) return main;
        Vec2? best = null;
        float distance = float.PositiveInfinity;
        void Test(Vec2? hit, Matrix transform, Box bounds)
        {
            if (hit is not {} p || !bounds.Contains(p)) return;
            float d = (transform.Transform(CurveAt(p.x).Bend(Local(p.x, p.y))) - pointer.position).MagnitudeSq;
            if (d < distance) { distance = d; best = p; }
        }
        Test(main, mainWorld, new(0, 0, BrowserWidth, ContentHeight));
        Test(main, mainWorld, AppendBounds);
        Test(Project(ray, navWorld.Inverse), navWorld, new(NavX, NavY, NavWidth, NavHeight));
        Test(Project(ray, queueWorld.Inverse, queueCurve), queueWorld, new(QueueX, QueueY, QueueWidth, QueueHeight));
        return best;
    }

    internal void DrawMain() { world = mainWorld; drawingCurve = mainCurve; }

    static Vec2? Project(Ray? ray, Matrix inverse, WindowCurve curve = default)
    {
        if (ray is not { } pointer) return null;
        Ray local = inverse.Transform(pointer);
        if (curve.Distance(local) is not {} distance) return null;
        Vec3 hit = local.position + local.direction * distance;
        return new(hit.x / Millimeter + Width / 2f, Height / 2f - hit.y / Millimeter);
    }

    static Color Rgb(uint value) =>
        new Color((value >> 16 & 255) / 255f, (value >> 8 & 255) / 255f, (value & 255) / 255f).ToLinear();

    void Block(Box box, Color color, float depth = .003f)
    {
        if (drawingCurve.K != 0) { Patch(box, 0, material, depth, color); return; }
        var size = new Vec3(box.W * Millimeter, box.H * Millimeter, 1);
        Mesh.Quad.Draw(material,
            Matrix.TRS(Local(box.X + box.W / 2f, box.Y + box.H / 2f, depth), Quat.Identity, size) * world, color);
    }

    public void Rule(int x, int y, int width) => Block(new(x, y, width, 2), Edge);

    const int PanelRadius = 22, TransportRadius = 28;

    public void Wing(int x, int y, int width, int height)
    {
        SelectWorld(x);
        Round(new(x, y, width, height), PanelRadius, x < 0 ? Rail : QueueSurface, .001f);
    }

    Box AppendBounds => new(RailX, 0, RailWidth, ContentHeight);

    public void AppendRail(int fileCount, Action append)
    {
        const string id = "append-checked";
        var box = AppendBounds;
        bool enabled = fileCount > 0;
        bool hot = enabled && (IsPointedAt(box) || focus == id);
        if (enabled) targets.Add(new(id, box, _ => append(), true, false, "체크한 파일·폴더를 재생목록 끝에 추가", null));
        Round(box, 20, hot ? Hover : QueueSurface, .001f);
        int cx = box.X + box.W / 2, cy = box.Y + box.H / 2 - 18;
        if (enabled) Round(new(cx - 27, cy - 27, 54, 54), 27, Primary);
        Color32 tint = (enabled ? DarkInk : Disabled).ToGamma();
        Vec3 At(int dx, int dy) => WorldPoint(Local(cx + dx, cy + dy, .005f));
        Lines.Add(At(-13, 0), At(13, 0), tint, .003f);
        Lines.Add(At(1, -12), At(13, 0), tint, .003f);
        Lines.Add(At(13, 0), At(1, 12), tint, .003f);
        if (enabled) Label(fileCount.ToString(), cx, cy + 56, RailWidth - 6, PanelType.Small, Ink, TextAlign.Center);
    }

    public void SelectionBox(string id, bool selected, int x, int y, int width, int height, Action action, bool overImage = false)
    {
        var box = new Box(x,y,width,height);
        targets.Add(new(id,box,_ => action(),true,false,null,null));
        int centerX = x + width / 2, centerY = y + height / 2;
        if (overImage) Round(new(centerX-20,centerY-20,40,40),20,Background,.005f);
        int radius = Math.Min(overImage ? 14 : 12, (height - 5) / 2);
        Round(new(centerX-radius, centerY-radius, 2*radius, 2*radius),radius, focus==id || IsPointedAt(box) ? Ink : selected ? Focus : Muted,.006f);
        int inner = radius - (selected || overImage ? 3 : 2);
        Round(new(centerX-inner, centerY-inner, 2*inner, 2*inner),inner,selected ? Selected : Background,.007f);
        if (!selected) return;
        Color32 color = Ink.ToGamma();
        Vec3 a = WorldPoint(Local(centerX - 5, centerY, .009f));
        Vec3 b = WorldPoint(Local(centerX - 1, centerY + 4, .009f));
        Vec3 c = WorldPoint(Local(centerX + 6, centerY - 5, .009f));
        Lines.Add(a, b, color, .002f);
        Lines.Add(b, c, color, .002f);
    }

    public void DropArea(int x, int y, int width, int height,int dropHeight)
    {
        dropZone = new Box(x, y, width, dropHeight);
        var point = DragPoint;
        bool over = transfer is not null && transferMoved && point is { } p && dropZone.Value.Contains(p);
        Round(new(x,y,width,height), 16, over ? Selected : Rail, .003f);
        string label = over ? $"{transfer!.Label} 놓기"
            : transfer is not null && transferMoved ? "여기에 놓기" : "여기로 끌어 추가";
        Text(label, x + 6, y + height / 2, width - 12, PanelType.Small, center: true);
    }

    public void Text(string value, int x, int y, int width, PanelType type, bool right = false, bool center = false, bool warning = false)
    {
        var align = center ? TextAlign.Center : right ? TextAlign.CenterRight : TextAlign.CenterLeft;
        Label(value, x + (center ? width / 2f : right ? width : 0), y, width, type,
            warning ? Warning : type == PanelType.Small ? Muted : Ink, align);
    }

    public int TextWidth(string text, PanelType type) =>
        (int)Math.Ceiling(StereoKit.Text.Size(text, styles[(int)type]).x / Millimeter);

    public void PathLink(string id, string text, int x, int y, int width, int height, Action? select)
    {
        var box = new Box(x, y, width, height);
        if (select is not null)
        {
            targets.Add(new(id, box, _ => select(), true, false, null, null));
            if (focus == id || IsPointedAt(box)) Block(box, Hover);
        }
        Label(text, x + 5, y + height / 2f, width - 10, PanelType.Small,
            select is null ? Ink : Focus, TextAlign.CenterLeft);
    }

    void Label(string value, float x, float y, int width, PanelType type, Color tint, TextAlign align,
        float depth = .009f, bool tail = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var style = styles[(int)type];
        var shown = Shorten(value, width, type, style, tail);
        if (drawingCurve.K != 0)
        {
            float advance = StereoKit.Text.Size(shown,style).x / Millimeter;
            float left = x - (align == TextAlign.Center ? advance/2 : align == TextAlign.CenterRight ? advance : 0);
            foreach (var (part,w) in LabelRuns(shown,type,style))
            {
                float cx = left + w/2;
                labels.Add((part, Matrix.TR(Local(cx,y,depth), FaceViewer) * AtX(cx), style,tint,TextAlign.Center));
                left += w;
            }
            return;
        }
        labels.Add((shown, Matrix.TR(Local(x, y, depth), FaceViewer) * world, style, tint, align));
    }

    // Measuring new glyphs can grow StereoKit's atlas. Emit vertices after both
    // panels have measured every label, so all UVs use its final dimensions.
    public void SubmitLabels()
    {
        foreach (var item in labels)
            StereoKit.Text.Add(item.Text, item.Pose, item.Style, item.Color, item.Align, item.Align);
        labels.Clear();
    }

    readonly Dictionary<string,(string Title,string Format)> filmNames = new(StringComparer.Ordinal);

    (string Title,string Format) FilmName(string file)
    {
        if (filmNames.TryGetValue(file,out var name)) return name;
        string title=Path.GetFileNameWithoutExtension(MediaLibrary.DisplayName(file));
        var suffix=System.Text.RegularExpressions.Regex.Match(title,
            @"(?i)[ _.-]+(?:VR)?(180|360)[ _.-]+(SBS|TB|LR|RL|OU|MONO)$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        string format="";
        if (suffix.Success && suffix.Index>0)
        {
            format="VR"+suffix.Groups[1].Value+" · "+suffix.Groups[2].Value.ToUpperInvariant();
            title=title[..suffix.Index];
        }
        if (filmNames.Count>=256) filmNames.Clear();
        return filmNames[file]=(title.Length==0 ? file : title,format);
    }

    const int NameStart = 143;
    int DateStart => 825 + WidthChange;
    int SizeRight => 1184 + WidthChange;
    int DurationRight => BrowserWidth - 35;
    int NameWidth => DateStart - NameStart - 24;
    static PanelType NameType(int height) => height < 40 ? PanelType.FileDetail : height < 60 ? PanelType.Small : PanelType.Body;

    public bool DetailNameClipped(string name, int height) => TextWidth(name, NameType(height)) > NameWidth;

    public void DetailsHeader(int y, FolderSort? sort, Action<FolderSortKey> onSort)
    {
        Header(FolderSortKey.Name, 30, DateStart - 10, NameStart, TextAlign.CenterLeft);
        Header(FolderSortKey.Modified, DateStart - 10, 1065 + WidthChange, DateStart, TextAlign.CenterLeft);
        Header(FolderSortKey.Size, 1065 + WidthChange, SizeRight + 10, SizeRight, TextAlign.CenterRight);
        Header(FolderSortKey.Duration, SizeRight + 10, BrowserWidth - 25, DurationRight, TextAlign.CenterRight);
        Rule(30, y+19, BrowserWidth-60);

        void Header(FolderSortKey key, int left, int right, int anchor, TextAlign align)
        {
            string label = FolderSort.Label(key);
            var color = Muted;
            if (sort is { } current)
            {
                var box = new Box(left, y-22, right-left, 44);
                string id = $"sort-{key}";
                targets.Add(new(id, box, _ => onSort(key), true, false, label + " 정렬", null));
                if (focus == id || IsPointedAt(box)) Round(box, 6, Hover);
                label = current.Header(key);
                if (current.Key == key) color = Focus;
            }
            Label(label, anchor, y, align == TextAlign.CenterLeft ? right-anchor : anchor-left, PanelType.Small, color, align);
        }
    }

    public void DetailRow(string id, LibraryEntry entry, int y, int height, Action activate, bool selected, bool playing,
        Material? thumbnail, string duration, Transfer? transfer)
    {
        const int left = 74;
        var box = new Box(left, y, BrowserWidth-left-25, height);
        targets.Add(new(id, box, _ => activate(), true, false, null, transfer));
        bool hot = focus == id || IsPointedAt(box);
        if (selected || hot)
            Round(new(30, y + 2, BrowserWidth - 60, height - 4), 8, hot ? Hover : Selected);
        int cy = y + height/2;
        if (thumbnail is null) Symbol(entry.IsDirectory ? Symbols.Folder : Symbols.Video, left+29, cy,
            entry.IsDirectory ? Primary : Muted);
        else
        {
            float h = Math.Min(38, height - 14) * Millimeter;
            Mesh.Quad.Draw(thumbnail, Matrix.TRS(Local(left+29,cy,.006f),FaceViewer,new Vec3(h*1.53f,h,1))*AtX(left+29));
        }
        Label(entry.Name, NameStart, cy, NameWidth, NameType(height), playing ? Focus : Ink, TextAlign.CenterLeft);
        string date = entry.ModifiedUtc == default ? "—" :
            entry.ModifiedUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm", CultureInfo.InvariantCulture);
        Label(date, DateStart, cy, 246, PanelType.Small, Ink, TextAlign.CenterLeft);
        Label(LibraryDurations.FormatSize(entry.SizeBytes), SizeRight, cy, 129, PanelType.Small, Ink, TextAlign.CenterRight);
        Label(duration, DurationRight, cy, 138, PanelType.Small, Ink, TextAlign.CenterRight);
        Block(new(35, y+height, BrowserWidth-70, 1), Edge);
    }

    public void QueueAccess(string id,int count,Action open)
    {
        var box=new Box(852 + WidthChange,20,259,58);
        dropZone=box;
        bool dropping=transfer is not null && transferMoved;
        bool hot=IsPointedAt(box) || focus==id;
        targets.Add(new(id,box,_=>open(),true,false,"저장 목록과 재생목록 보기",null));
        Round(box,20,dropping ? Selected : hot ? Hover : Footer);
        string label=dropping ? $"{transfer!.Label} 놓기" : $"재생목록   {count}";
        Label(label,box.X+box.W/2,box.Y+box.H/2,box.W-20,PanelType.Small,dropping ? Focus : Ink,TextAlign.Center);
    }

    public void FilmTile(string id,string name,string detail,int x,int y,int width,Action open,
        bool selected,bool folder,Material? thumbnail,Transfer? transfer)
    {
        const int posterHeight=113, height=184;
        var box=new Box(x,y,width,height);
        targets.Add(new(id,box,_=>open(),true,false,null,transfer));
        bool hot=IsPointedAt(box) || focus==id;
        if (hot || selected) Round(box,12,hot ? Hover : Selected);
        var poster=new Box(x+4,y+4,width-8,posterHeight);
        if (thumbnail is not null)
            if (drawingCurve.K != 0) Patch(poster,12,thumbnail,.004f,Color.White,Math.Min(1,240f*poster.H/(154f*poster.W)));
            else Shape(poster,12).Draw(thumbnail,Matrix.T(Local(poster.X+poster.W/2f,poster.Y+poster.H/2f,.004f))*world);
        else
        {
            Round(poster,12,folder ? FolderSlate : Footer,.004f);
            Symbol(folder ? Symbols.Folder : Symbols.Video,x+width/2,y+posterHeight/2,folder ? Primary : Muted);
        }
        var (title,format)=folder ? (name,"") : FilmName(name);
        if (format.Length>0) detail += "   ·   "+format;
        Label(title,x+15,y+140,width-30,PanelType.Body,Ink,TextAlign.CenterLeft);
        Label(detail,x+15,y+169,width-30,PanelType.FileDetail,selected ? Focus : Muted,TextAlign.CenterLeft);
    }

    public void QueueRow(string id, int number, string filename, int x, int y, int width,
        bool selected, bool playing, Material? thumbnail, Action select)
    {
        var box = new Box(x,y,width,67);
        targets.Add(new(id,box,_=>select(),true,false,null,null));
        if (selected || IsPointedAt(box) || focus == id) Round(box,12,selected ? Selected : Hover);
        if (playing) Symbol(Symbols.Play,x+24,y+32,Primary);
        else Label(number.ToString("00"),x+6,y+33,50,PanelType.Small,Focus,TextAlign.CenterLeft);
        int poster=x+47;
        if (thumbnail is not null)
            Mesh.Quad.Draw(thumbnail,Matrix.TRS(Local(poster+40,y+33,.006f),FaceViewer,new Vec3(.080f,.051f,1))*AtX(poster+40));
        else Symbol(Symbols.Video,poster+40,y+33,Muted);
        string title=FilmName(filename).Title;
        RowName(title,x+143,y+33,width-147,Ink);
        Rule(x+143,y+66,width-143);
    }

    // Keep the start and end of paths/names visible. Cut only at text element boundaries.
    string Shorten(string value, int width, PanelType type, TextStyle style, bool tail = false)
    {
        var key = (value, width, type, tail);
        if (shortened.TryGetValue(key, out string? cached)) return cached;
        string text = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        if (StereoKit.Text.Size(text, style).x > width * Millimeter)
        {
            int[] elements = StringInfo.ParseCombiningCharacters(text);
            int low = 0, high = elements.Length - 1;
            string fitted = "…";
            while (low <= high)
            {
                int count = (low + high) / 2;
                int suffix = tail ? count : count / 2;
                string candidate = text[..elements[count - suffix]] + "…" + (suffix == 0 ? "" : text[elements[^suffix]..]);
                if (StereoKit.Text.Size(candidate, style).x <= width * Millimeter)
                {
                    fitted = candidate;
                    low = count + 1;
                }
                else high = count - 1;
            }
            text = fitted;
        }
        if (shortened.Count >= 512) shortened.Clear();
        return shortened[key] = text;
    }

    bool IsPointedAt(Box box) =>
        (right.Point is { } rp && box.Contains(rp)) ||
        (left.Point is { } lp && box.Contains(lp)) ||
        (mouse is { } mp && box.Contains(mp));

    Color ControlFill(string id, Box box, PanelTone tone, Action<float>? action, bool keyboard = true,
        bool drag = false, string? tip = null, Transfer? transfer = null)
    {
        if (action is null)
        {
            Round(box, 12, Footer);
            return Disabled;
        }

        targets.Add(new(id, box, action, keyboard, drag, tip, transfer));
        bool keyed = focus == id;
        bool pointed = IsPointedAt(box);
        Color color = tone switch
        {
            PanelTone.Primary => pointed || keyed ? Focus : Primary,
            PanelTone.Selected => pointed || keyed ? Hover : Selected,
            _ => pointed || keyed ? Hover : Control
        };
        if (keyed || pointed || tone == PanelTone.Selected)
            Round(new(box.X - 2, box.Y - 2, box.W + 4, box.H + 4), 14, Focus);
        Round(box, 12, color, .004f);
        return tone == PanelTone.Primary ? DarkInk : Ink;
    }

    public void Button(string id, string label, int x, int y, int width, int height, Action? action,
        PanelTone tone = PanelTone.Normal, PanelType type = PanelType.Body)
    {
        var color = ControlFill(id, new(x, y, width, height), tone, action is null ? null : _ => action());
        Label(label, x + width / 2f, y + height / 2f, width - 20, type, color, TextAlign.Center);
    }

    public void Tab(string id, string label, int x, int y, int width, bool selected, Action activate)
    {
        var box = new Box(x,y,width,55);
        targets.Add(new(id,box,_=>activate(),true,false,null,null));
        if (focus == id || IsPointedAt(box)) Block(box,Hover);
        if (selected) Block(new(x,y+52,width,3),Focus,.005f);
        Label(label,x+width/2f,y+25,width-8,PanelType.Body,selected ? Ink : Muted,TextAlign.Center);
    }

    public void IconButton(string id, TransportIcon icon, string tip, int x, int y, int width, int height, Action action,
        PanelTone tone = PanelTone.Normal, int seekSeconds = 5)
    {
        ControlFill(id, new(x, y, width, height), tone, _ => action(), tip: tip);
        float cx = x + width / 2f, cy = y + height / 2f;
        Color32 color = (tone == PanelTone.Primary ? DarkInk : Ink).ToGamma();
        void Stroke(float x1, float y1, float x2, float y2) => Lines.Add(
            WorldPoint(Local(cx + x1, cy + y1, .009f)), WorldPoint(Local(cx + x2, cy + y2, .009f)), color, .0026f);
        void Outline(int left, int top, int right, int bottom)
        {
            Stroke(left, top, right, top);
            Stroke(right, top, right, bottom);
            Stroke(right, bottom, left, bottom);
            Stroke(left, bottom, left, top);
        }
        switch (icon)
        {
            case TransportIcon.Replay:
                Stroke(-10, -3, -10, -11); Stroke(-10, -3, -3, -3);
                Stroke(-10, -3, -4, -9); Stroke(-4, -9, 6, -9); Stroke(6, -9, 11, -3);
                Stroke(11, -3, 11, 6); Stroke(11, 6, 6, 11); Stroke(6, 11, -4, 11); Stroke(-4, 11, -9, 7);
                break;
            case TransportIcon.Play:
                for (int row = -12; row <= 12; row += 2)
                    Stroke(-8, row, 13 - Math.Abs(row) * 1.65f, row);
                break;
            case TransportIcon.Pause:
                Block(new((int)cx - 9, (int)cy - 12, 6, 24), DarkInk, .009f);
                Block(new((int)cx + 3, (int)cy - 12, 6, 24), DarkInk, .009f);
                break;
            case TransportIcon.Back:
            case TransportIcon.Forward:
                int direction = icon == TransportIcon.Back ? -1 : 1;
                Stroke(-12 * direction, -5, 2 * direction, -5);
                Stroke(2 * direction, -5, -4 * direction, -11);
                Stroke(2 * direction, -5, -4 * direction, 1);
                Label(seekSeconds.ToString(), cx + direction * 12, cy + 5, 36, PanelType.Small, Ink, TextAlign.Center);
                break;
            case TransportIcon.Center:
                Outline(-10, -10, 10, 10);
                Stroke(0, -15, 0, -5); Stroke(0, 5, 0, 15);
                Stroke(-15, 0, -5, 0); Stroke(5, 0, 15, 0);
                break;
            case TransportIcon.Volume:
            case TransportIcon.Mute:
                Stroke(-14, -4, -8, -4); Stroke(-8, -4, 0, -10); Stroke(0, -10, 0, 10);
                Stroke(0, 10, -8, 4); Stroke(-8, 4, -14, 4); Stroke(-14, 4, -14, -4);
                if (icon == TransportIcon.Mute)
                {
                    Stroke(5, -5, 14, 5); Stroke(5, 5, 14, -5);
                }
                else
                {
                    Stroke(5, -5, 9, 0); Stroke(9, 0, 5, 5);
                    Stroke(9, -9, 15, 0); Stroke(15, 0, 9, 9);
                }
                break;
            case TransportIcon.Subtitles:
                Outline(-14, -9, 14, 9);
                Stroke(-9, 0, -4, 0); Stroke(0, 0, 8, 0); Stroke(-8, 4, 8, 4);
                break;
            case TransportIcon.Hide:
                Stroke(-9, 0, 9, 0);
                break;
        }
    }

    public void Row(string id, string title, string detail, int x, int y, int width, int height, Action? action,
        bool selected = false, Transfer? transfer = null, bool? folder = null, bool oneLine = false, string? stamp = null, int detailWidth = 119)
    {
        var color = ControlFill(id, new(x, y, width, height), selected ? PanelTone.Selected : PanelTone.Normal,
            action is null ? null : _ => action(), transfer: transfer);
        int stampWidth = stamp is null ? 0 : 167;
        int rightSpace = (detail.Length > 0 ? detailWidth + 25 : 18) + stampWidth;
        int indent = folder.HasValue ? 53 : 16;
        if (folder is { } isFolder) FileGlyph(x + 26, y + height / 2f, isFolder);
        int labelWidth = width - rightSpace - indent - 6;
        if (oneLine)
            Label(title, x + indent, y + height / 2f, labelWidth, PanelType.Small, color, TextAlign.CenterLeft, tail: true);
        else if (Shorten(title, labelWidth, PanelType.Body, styles[(int)PanelType.Body]) == title)
            Label(title, x + indent, y + height / 2f, labelWidth, PanelType.Body, color, TextAlign.CenterLeft);
        else
            RowName(title, x + indent, y + height / 2f, labelWidth, color);
        Label(detail, x + width - 16 - stampWidth, y + height / 2f, detailWidth, PanelType.Small, selected ? Ink : Muted, TextAlign.CenterRight);
        if (stamp is not null) Label(stamp, x + width - 16, y + height / 2f, 152, PanelType.Small, Muted, TextAlign.CenterRight);
    }

    void FileGlyph(float x, float y, bool folder)
    {
        Color32 color = (folder ? Focus : Ink).ToGamma();
        Vec3 Point(float dx, float dy) => WorldPoint(Local(x + dx, y + dy, .009f));
        if (folder)
        {
            Lines.Add(Point(-12, -7), Point(-4, -7), color, .0023f);
            Lines.Add(Point(-4, -7), Point(0, -3), color, .0023f);
            Lines.Add(Point(0, -3), Point(12, -3), color, .0023f);
            Lines.Add(Point(12, -3), Point(12, 9), color, .0023f);
            Lines.Add(Point(12, 9), Point(-12, 9), color, .0023f);
            Lines.Add(Point(-12, 9), Point(-12, -7), color, .0023f);
            return;
        }
        Lines.Add(Point(-9, -10), Point(5, -10), color, .0023f);
        Lines.Add(Point(5, -10), Point(10, -5), color, .0023f);
        Lines.Add(Point(10, -5), Point(10, 10), color, .0023f);
        Lines.Add(Point(10, 10), Point(-9, 10), color, .0023f);
        Lines.Add(Point(-9, 10), Point(-9, -10), color, .0023f);
        Lines.Add(Point(-4, 1), Point(5, 1), color, .0023f);
    }

    void RowName(string name, float x, float y, int width, Color color)
    {
        var style = styles[(int)PanelType.Small];
        if (Shorten(name, width, PanelType.Small, style) == name)
        {
            Label(name, x, y, width, PanelType.Small, color, TextAlign.CenterLeft);
            return;
        }

        var detail = styles[(int)PanelType.FileDetail];
        int split = FittingStart(name, width, detail);
        int wordBreak = name.LastIndexOf(' ', split);
        if (wordBreak > 0 && split - wordBreak < 10) split = wordBreak;
        Label(name[..split].TrimEnd(), x, y - 13, width, PanelType.FileDetail, color, TextAlign.CenterLeft);
        Label(name[split..].TrimStart(), x, y + 13, width, PanelType.FileDetail, color, TextAlign.CenterLeft);
    }

    static int FittingStart(string value, int width, TextStyle style)
    {
        var starts = StringInfo.ParseCombiningCharacters(value);
        int low = 0, high = starts.Length - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (StereoKit.Text.Size(value[..starts[mid]], style).x <= width * Millimeter) low = mid;
            else high = mid - 1;
        }
        return starts[low];
    }

    public float Range(string id, double position, int x, int y, int width, int height, Action<float> activate, string tip)
    {
        const int padding = 14;
        int trackWidth = width - 2 * padding;
        var box = new Box(x, y, width, height);
        float ConvertFraction(float fraction) => Math.Clamp((fraction * width - padding) / trackWidth, 0, 1);
        ControlFill(id, box, PanelTone.Normal, f => activate(ConvertFraction(f)), keyboard: false, drag: true, tip: tip);
        float value = (float)Math.Clamp(double.IsFinite(position) ? position : 0, 0, 1);
        if (dragging == id)
        {
            UpdateDrag(box);
            value = ConvertFraction(dragFraction);
        }
        int fill = (int)(value * trackWidth);
        int center = y + height / 2;
        int thickness = id == "seek" ? 10 : 6;
        Block(new(x + padding, center - thickness / 2, trackWidth, thickness), Hover, .006f);
        if (fill > 0) Block(new(x + padding, center - thickness / 2, fill, thickness), Focus, .007f);
        Block(new(x + padding + fill - 5, center - 11, 10, 22), Ink, .008f);
        return value;
    }

    public void ResetFocus() => focus = null;
    public bool IsDragging => dragging is not null || Resizing;
    public void CancelDrag()
    {
        folderResize.Cancel(); galleryResize.Cancel(); queueResize.Cancel(); navResize.Cancel();
        transportResize.Cancel(); libraryResize.Cancel(); welcomeResize.Cancel();
        dragging = null;
        transfer = null;
        transferMoved = false;
    }

    bool DraggingHeld => dragSource switch { Source.Right => rightHeld, Source.Left => leftHeld, _ => mouseHeld };
    bool DraggingTracked => dragSource switch { Source.Right => right.Ray.HasValue, Source.Left => left.Ray.HasValue, _ => mouseRay.HasValue };
    Vec2? DragPoint => dragSource switch { Source.Right => right.Point, Source.Left => left.Point, _ => mouse };
    void UpdateDrag(Box box)
    {
        Vec2? point = DragPoint;
        if (point is { } p && DraggingHeld) dragFraction = Math.Clamp((p.x - box.X) / box.W, 0, 1);
    }

    bool InPanel(Vec2 point) =>
        (compact ? new Box(0, TransportTop, Width, TransportHeight)
            : new Box(0, 0, browser ? BrowserWidth : expanded ? LibraryWidth : Width, expanded ? ContentHeight : Height)).Contains(point)
        || browser && AppendBounds.Contains(point)
        || wings && (new Box(NavX, NavY, NavWidth, NavHeight).Contains(point) || new Box(QueueX, QueueY, QueueWidth, QueueHeight).Contains(point));

    // Route rays through the nearer transport before testing the library behind it.
    public PanelInput MaskTransport(Pose dock, PanelInput input)
    {
        var basis = new WindowRect(0, TransportTop, Width, TransportHeight);
        var rect = transportResize.Bounds(basis);
        Matrix dockInverse = transportResize.PlacedPlane(basis, Matrix.T(Local(0, 0)) * dock.ToMatrix()).Inverse;

        bool Covered(Ray? pointer)
        {
            if (pointer is not {} ray) return false;
            Ray local = dockInverse.Transform(ray);
            if (transportResize.Curve(rect).Distance(local) is not {} distance) return false;
            if (ProjectVisible(ray) is {} panelHit && InPanel(panelHit))
            {
                var position = WorldAt(panelHit.x).Transform(CurveAt(panelHit.x).Bend(Local(panelHit.x, panelHit.y)));
                if ((position - ray.position).MagnitudeSq < (ray.direction * distance).MagnitudeSq) return false;
            }
            var hit = local.position + local.direction * distance;
            Vec2 p = new(hit.x * 1000, -hit.y * 1000);
            if (p.x >= rect.X && p.x <= rect.X + rect.W && p.y >= rect.Y && p.y <= rect.Y + rect.H ||
                WindowMove.Near(rect, p)) return true;
            for (int c = 0; c < 4; c++)
                if (ResizeOutline.Hit(rect, c, TransportRadius * rect.W / basis.W, p)) return true;
            return false;
        }
        if (Covered(input.RightRay)) input = input with { RightRay = null };
        if (Covered(input.LeftRay)) input = input with { LeftRay = null };
        if (Covered(input.MouseRay)) input = input with { MouseRay = null, MouseClick = false };
        return input;
    }

    public PanelInput MaskCoveredPointers(PanelInput input)
    {
        if (resizeConsumed || dragging != null) return input with { RightRay = null, LeftRay = null, MouseRay = null, MouseClick = false };
        if (right.Point is { } r && InPanel(r)) input = input with { RightRay = null, RightTrigger = 0 };
        if (left.Point is { } l && InPanel(l)) input = input with { LeftRay = null, LeftTrigger = 0 };
        if (mouse is { } m && InPanel(m)) input = input with { MouseRay = null, MouseClick = false, MouseHeld = false };
        return input;
    }

    public string? PointedOrFocused()
    {
        int hovered = targets.FindIndex(target => IsPointedAt(target.Box));
        return hovered < 0 ? focus : targets[hovered].Id;
    }

    internal object PointerLayout => new
    {
        headRowFraction = browser ? Project(new Ray(Input.Head.position, Input.Head.Forward), world.Inverse)?.y / ContentHeight : null,
        headPlaneDistance = browser ? (float?)Vec3.Dot(world.Translation - Input.Head.position, world.Transform(Vec3.Forward) - world.Translation) : null,
        mouse = mouse is { } point ? new[] { point.x, point.y } : null,
        cursor = new[] { Input.Mouse.pos.x, Input.Mouse.pos.y },
        targets = targets.Select(target => new
        {
            target.Id, x = target.Box.X + target.Box.W / 2, y = target.Box.Y + target.Box.H / 2
        }).ToArray(),
        drop = dropZone is { } box ? new[] { box.X + box.W / 2, box.Y + box.H / 2 } : null,
        dragging
    };

    public string[] Wrap(string text, int width, PanelType type)
    {
        var style = styles[(int)type];
        var wrapped = new List<string>();
        while (StereoKit.Text.Size(text, style).x > width * Millimeter)
        {
            int split = FittingStart(text, width, style);
            if (split <= 0) break;
            int space = text.LastIndexOf(' ', split);
            if (space > 0 && split - space < 10) split = space;
            wrapped.Add(text[..split].TrimEnd());
            text = text[split..].TrimStart();
        }
        if (text.Length > 0) wrapped.Add(text);
        return wrapped.ToArray();
    }

    public void End(int focusMove, bool activate)
    {
        int index = focus is null ? -1 : targets.FindIndex(t => t.Keyboard && t.Id == focus);
        if (index < 0) focus = null;
        if (focusMove != 0 && targets.Count > 0)
        {
            int next = index < 0 ? (focusMove > 0 ? -1 : 0) : index;
            for (int i = 0; i < targets.Count; i++)
            {
                next = (next + focusMove + targets.Count) % targets.Count;
                if (!targets[next].Keyboard) continue;
                index = next;
                focus = targets[index].Id;
                break;
            }
        }

        bool Click(Vec2? point, Source source)
        {
            if (point is not { } hit) return false;
            foreach (var target in targets)
            {
                if (!target.Box.Contains(hit)) continue;
                var fraction = (hit.x - target.Box.X) / target.Box.W;
                if (target.Drag || target.Transfer is not null)
                {
                    dragging = target.Id;
                    dragFraction = fraction;
                    dragSource = source;
                    transfer = target.Transfer;
                    transferStart = hit;
                    transferMoved = false;
                }
                else target.Activate(fraction);
                return true;
            }
            return false;
        }

        DrawPointer(right);
        DrawPointer(left);
        if (mouseRay.HasValue && mouse is { } mousePoint && InPanel(mousePoint))
        {
            SelectWorld(mousePoint.x);
            Block(new((int)mousePoint.x - 3, (int)mousePoint.y - 3, 6, 6), Ink, .013f);
        }
        DrawMain();

        if (compact || expanded)
        {
            int pointed = targets.FindIndex(t => t.Id == dragging || IsPointedAt(t.Box));
            int tip = pointed >= 0 ? pointed : index;
            if (tip >= 0 && targets[tip].Tip is { } label)
                {
                if (compact) Text(label, 29, 378, 862, PanelType.Small);
                else { SelectWorld(targets[tip].Box.X); Tooltip(targets[tip].Box, label); DrawMain(); }
            }
        }
        if (resizeConsumed) return;
        if (dragging is { } dragId)
        {
            int active = targets.FindIndex(t => t.Id == dragId);
            if (active < 0 || !DraggingTracked) CancelDrag();
            else if (transfer is { } dragged)
            {
                var point = DragPoint;
                if (point is { } p) transferMoved |= (p - transferStart).MagnitudeSq >= 20 * 20;
                if (DraggingHeld && transferMoved && point is { } pHeld && dropZone?.Contains(pHeld) != true)
                {
                    int x = (int)Math.Clamp(pHeld.x + 14, -260, LibraryWidth + 108);
                    int y = (int)Math.Clamp(pHeld.y - 46, 107, 675);
                    Block(new(x, y, 240, 42), dropZone?.Contains(pHeld) == true ? Selected : Hover, .015f);
                    // Show the count as part of the destination highlight, with no array of flying rows.
                    Label(dragged.Label, x + 120, y + 21, 218, PanelType.Small, Ink, TextAlign.Center, depth: .019f);
                }
                else if (!DraggingHeld)
                {
                    bool moved = transferMoved;
                    CancelDrag();
                    if (moved && point is { } released && dropZone?.Contains(released) == true) dragged.Drop();
                    else if (!moved && point is { } clicked && targets[active].Box.Contains(clicked)) targets[active].Activate(.5f);
                }
            }
            else if (!DraggingHeld)
            {
                CancelDrag();
                targets[active].Activate(dragFraction);
            }
            return;
        }
        if (right.Click && Click(right.Point, Source.Right) || left.Click && Click(left.Point, Source.Left) ||
            mouseClick && Click(mouse, Source.Mouse))
            return;
        if (activate && index >= 0)
            targets[index].Activate(.5f);
    }

    void DrawPointer(Pointer pointer)
    {
        if (pointer.Ray is not { } ray || pointer.Point is not { } hit || !InPanel(hit)) return;
        SelectWorld(hit.x);
        Vec3 tip = WorldPoint(Local(hit.x, hit.y, .014f));
        Lines.Add(ray.position, tip, new Color32(193, 179, 165, 115), .0018f);
        Block(new((int)hit.x - 3, (int)hit.y - 3, 6, 6), Ink, .013f);
    }

#if DEBUG
    internal Ray? ProbeRay(string id, float fraction)
    {
        int index = targets.FindIndex(t => t.Id == id);
        if (index < 0) return null;
        var box = targets[index].Box;
        return ProbeRayAt(box.X + box.W * fraction, box.Y + box.H / 2f);
    }

    internal Matrix ProbePlane(bool queue) => queue ? queueWorld : mainWorld;
    internal Vec3 ProbeWorldPoint(float x, float y) => WorldAt(x).Transform(CurveAt(x).Bend(Local(x,y)));
    internal bool FolderHighlighted => folderResize.Highlighted;
    internal Ray ProbeRayAt(float x, float y, bool onQueue = false)
    {
        var transform = onQueue ? queueWorld : WorldAt(x);
        var curve = onQueue ? queueCurve : CurveAt(x);
        Vec3 local = Local(x,y);
        Vec3 end = transform.Transform(curve.Bend(local));
        Vec3 start = curve.K == 0 ? WorldPoint(Local(550,720,.85f)) :
            transform.Transform(curve.Bend(local) + new Vec3(-2*curve.K*(local.x-curve.Center),0,1)*.35f);
        return new Ray(start, (end - start).Normalized);
    }

    internal bool ProbePointed(string id) => targets.Any(t => t.Id == id && IsPointedAt(t.Box));
    internal string? ProbeFocus => focus;
    internal bool ProbeDropActive => transferMoved && DragPoint is { } point && dropZone?.Contains(point) == true;
    internal Ray? ProbeDropRay(bool inside)
    {
        if (dropZone is not { } zone) return null;
        return ProbeRayAt(inside ? zone.X + zone.W / 2f : LibraryWidth - 15, inside ? zone.Y + zone.H / 2f : 146);
    }
#endif
}
