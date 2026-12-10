using StereoKit;

namespace ParallaxPlayer;

// Segoe MDL2 Assets ships with the Windows versions supported by the player.
internal static class Symbols
{
    public const char Home = '\uE80F', Back = '\uE72B', Forward = '\uE72A', Up = '\uE74A', Refresh = '\uE72C', Drives = '\uE977', Folder = '\uE8B7',
        Recent = '\uE823', Star = '\uE734', Starred = '\uE735', Expand = '\uE740', Settings = '\uE713',
        Close = '\uE711', Add = '\uE710', Trash = '\uE74D', Save = '\uE74E', Remove = '\uE738', Prev = '\uE892',
        Next = '\uE893', Play = '\uE768', Left = '\uE76B', Right = '\uE76C', Video = '\uE714', Link = '\uE71B';
}

internal sealed partial class PanelSurface
{
    static readonly Color Rail = Rgb(PlayerPalette.Rail), QueueSurface = Rgb(PlayerPalette.Panel), FolderSlate = Rgb(PlayerPalette.Selection);
    readonly Dictionary<(int W, int H, int R), Mesh> roundedMeshes = [];
    readonly TextStyle symbolStyle = TextStyle.FromFont(
#if ANDROID
        Default.Font,
#else
        Font.FromFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segmdl2.ttf")) ?? Default.Font,
#endif
        .026f, Color.White);
    readonly Dictionary<char, Material?> iconMaterials = [];

    void Round(Box box, int radius, Color tint, float z = .003f)
    {
        radius = Math.Min(radius, Math.Min(box.W, box.H) / 2);
        if (radius < 1) { Block(box, tint, z); return; }
        if (drawingCurve.K != 0) { Patch(box,radius,material,z,tint); return; }
        var mesh = Shape(box, radius);
        mesh.Draw(material, Matrix.T(Local(box.X + box.W * .5f, box.Y + box.H * .5f, z)) * world, tint);
    }

    Mesh Shape(Box box, int radius)
    {
        var key = (box.W, box.H, radius);
        if (!roundedMeshes.TryGetValue(key, out var mesh))
        {
            const int perCorner = ResizeOutline.ArcSamples, edges = 4 * perCorner;
            Vertex[] vertices = new Vertex[edges + 1];
            uint[] indices = new uint[edges * 3];
            Vec2 Uv(float x, float y) => new(.5f + x / box.W, .5f - y / box.H * Math.Min(1, 240f * box.H / (154f * box.W)));
            vertices[0] = new(Vec3.Zero, -Vec3.Forward, Uv(0, 0));
            for (int i = 0; i < edges; i++)
            {
                int corner = i / perCorner;
                float angle = (corner + (float)(i % perCorner) / (perCorner - 1)) * MathF.PI / 2;
                float x = (corner is 0 or 3 ? 1 : -1) * (box.W * .5f - radius) + radius * MathF.Cos(angle);
                float y = (corner < 2 ? 1 : -1) * (box.H * .5f - radius) + radius * MathF.Sin(angle);
                vertices[i + 1] = new(new Vec3(x * Millimeter, y * Millimeter, 0), -Vec3.Forward, Uv(x, y));
                indices[3 * i + 1] = (uint)(i + 1);
                indices[3 * i + 2] = (uint)((i + 1) % edges + 1);
            }
            mesh = new Mesh();
            mesh.SetVerts(vertices);
            mesh.SetInds(indices);
            roundedMeshes[key] = mesh;
        }
        return mesh;
    }

    static Material? MakeIcon(char glyph)
    {
        // Center the visible outline. Font advances and baselines include asymmetric whitespace.
#if ANDROID
        return AndroidArtwork.Icon(glyph);
#else
        using var family = new System.Drawing.FontFamily("Segoe MDL2 Assets");
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        using var format = System.Drawing.StringFormat.GenericTypographic;
        path.AddString(glyph.ToString(), family, 0, 128, System.Drawing.PointF.Empty, format);
        if (path.PointCount == 0) return null;
        var bounds = path.GetBounds();
        const int canvas = 128;
        float scale = (canvas - 8) / Math.Max(bounds.Width, bounds.Height);
        using var transform = new System.Drawing.Drawing2D.Matrix(scale, 0, 0, scale,
            canvas / 2f - (bounds.Left + bounds.Width / 2) * scale,
            canvas / 2f - (bounds.Top + bounds.Height / 2) * scale);
        path.Transform(transform);
        using var bitmap = new System.Drawing.Bitmap(canvas, canvas);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.FillPath(System.Drawing.Brushes.White, path);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        if (Tex.FromMemory(stream.ToArray()) is not { } texture) return null;
        var result = Material.Unlit.Copy();
        result.SetTexture("diffuse", texture);
        result.Transparency = Transparency.Blend;
        result.DepthWrite = false;
        return result;
#endif
    }

    void Symbol(char glyph, int x, int y, Color color)
    {
        if (glyph == Symbols.Folder)
        {
            Color32 tint = color.ToGamma();
            Vec3 At(int dx, int dy) => WorldPoint(Local(x + dx, y + dy, .011f));
            ReadOnlySpan<(int X, int Y)> points = [(-16, -9), (-6, -9), (-2, -5), (16, -5), (16, 10), (-16, 10), (-16, -9)];
            for (int i = 1; i < points.Length; i++)
                Lines.Add(At(points[i - 1].X, points[i - 1].Y), At(points[i].X, points[i].Y), tint, .0024f);
            return;
        }
        if (!iconMaterials.TryGetValue(glyph, out var icon))
        {
            try { icon = MakeIcon(glyph); }
            catch (ArgumentException) { icon = null; }
            iconMaterials[glyph] = icon;
        }
        if (icon is not null)
        {
            Mesh.Quad.Draw(icon, Matrix.TRS(Local(x, y, .0045f), FaceViewer, new Vec3(.032f, .032f, 1)) * AtX(x), color);
            return;
        }
        string label = glyph.ToString();
        _ = StereoKit.Text.Size(label, symbolStyle);
        labels.Add((label, Matrix.TR(Local(x, y, .011f), FaceViewer) * AtX(x), symbolStyle, color, TextAlign.Center));
    }

    public void Tool(string id, char glyph, string tip, int x, int y, Action? action,
        bool active = false, bool primary = false, int size = 56)
    {
        var box = new Box(x, y, size, size);
        if (action is not null) targets.Add(new(id, box, _ => action(), true, false, tip, null));
        bool hot = action is not null && (IsPointedAt(box) || focus == id);
        if (primary || active || hot) Round(box, size / 2, primary && action is not null ? Primary : hot ? Hover : Selected);
        Color color = action is null ? Disabled : primary ? DarkInk : active ? Focus : Ink;
        int cx = x + size / 2, cy = y + size / 2;
        if (glyph is Symbols.Prev or Symbols.Play or Symbols.Next)
            TransportSymbol(glyph, cx, cy, color);
        else
            Symbol(glyph, cx, cy, color);
    }

    void TransportSymbol(char glyph, int cx, int cy, Color color)
    {
        // Keep each stroke close to its button face, including at oblique viewing angles.
        int direction = glyph == Symbols.Prev ? -1 : 1;
        Vec3 At(int dx, int dy) => WorldPoint(Local(cx + direction * dx, cy + dy, .004f));
        Color32 tint = color.ToGamma();
        bool play = glyph == Symbols.Play;
        int back = play ? -8 : -12, tip = play ? 16 : 6, halfHeight = play ? 14 : 12;
        Vec3 top = At(back, -halfHeight), point = At(tip, 0), bottom = At(back, halfHeight);
        Lines.Add(top, point, tint, .0024f);
        Lines.Add(point, bottom, tint, .0024f);
        Lines.Add(bottom, top, tint, .0024f);
        if (!play) Lines.Add(At(12, -halfHeight), At(12, halfHeight), tint, .0024f);
    }

    public void Navigation(string id, char glyph, string label, int x, int y, int width, bool active, Action action)
    {
        var box = new Box(x, y, width, 60);
        targets.Add(new(id, box, _ => action(), true, false, null, null));
        if (active || focus == id || IsPointedAt(box)) Round(box, 14, active ? Selected : Hover);
        Symbol(glyph, x + 34, y + 30, active ? Focus : Muted);
        Label(label, x + 69, y + 30, width - 76, PanelType.Body, Ink, TextAlign.CenterLeft);
    }

    public void Choice(string id, string label, int x, int y, int width, int height, Action? choose, bool selected)
    {
        var box = new Box(x, y, width, height);
        if (choose is not null) targets.Add(new(id, box, _ => choose(), true, false, null, null));
        if (selected || IsPointedAt(box) || focus == id) Round(box, height / 2, selected ? Selected : Hover);
        int cy = y + height / 2;
        Round(new(x + 16, cy - 9, 18, 18), 9, selected ? Focus : Muted, .006f);
        Round(new(x + 20, cy - 5, 10, 10), 5, selected ? Focus : Background, .007f);
        Label(label, x + 46, cy, width - 53, PanelType.Small, choose is null ? Disabled : Ink, TextAlign.CenterLeft);
    }

    public void Switch(string id, string label, int x, int y, int width, bool value, Action toggle, string? tip = null)
    {
        var box = new Box(x, y, width, 68);
        targets.Add(new(id, box, _ => toggle(), true, false, tip, null));
        if (focus == id || IsPointedAt(box)) Round(box, 14, Hover);
        Label(label, x + 6, y + 34, width - 119, PanelType.Body, Ink, TextAlign.CenterLeft);
        int track = label.Length == 0 ? Math.Min(76, width - 8) : 88;
        int height = track / 2, thumb = height - 10;
        int left = label.Length == 0 ? x + (width - track) / 2 : x + width - track - 8;
        int top = y + (68 - height) / 2;
        Round(new(left, top, track, height), height / 2, value ? Primary : Muted, .005f);
        Round(new(left + (value ? track - thumb - 5 : 5), top + 5, thumb, thumb), thumb / 2, value ? DarkInk : Background, .007f);
    }

    void Tooltip(Box anchor, string label)
    {
        int width = Math.Clamp((TextWidth(label, PanelType.Small) + 53) / 16 * 16, 96, 480);
        int x = Math.Clamp(anchor.X + anchor.W / 2 - width / 2, browser ? -297 : 4,
            (browser ? wings ? QueueX + QueueWidth : RailX + RailWidth : LibraryWidth) - width - 4);
        int y = anchor == AppendBounds ? anchor.Y + anchor.H / 2 + 91
            : anchor.Y > 610 ? anchor.Y - 49 : anchor.Y + anchor.H + 6;
        Round(new(x, y, width, 42), 12, Hover, .018f);
        Label(label, x + width / 2, y + 20, width - 12, PanelType.Small, Ink, TextAlign.Center, .022f);
    }

    public void LensMark(int x, int y, bool enabled)
    {
        // Two offset optical outlines identify the stereo controls at either scale.
        for (int eye = 0; eye < 2; eye++)
        {
            int cx = x + eye * 24;
            Round(new(cx, y, 52, 52), 26, enabled ? eye == 0 ? Primary : Focus : Muted, .004f + eye * .002f);
            Round(new(cx + 4, y + 4, 44, 44), 22, Background, .005f + eye * .002f);
        }
    }
}
