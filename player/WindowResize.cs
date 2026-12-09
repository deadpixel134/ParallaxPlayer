using StereoKit;

namespace ParallaxPlayer;

// Rectangles use millimetres from the upper left of a stable interaction plane.
internal readonly record struct WindowAngle(float X, float Y, float Z, float W, float PivotX, float PivotY, float ShiftX = 0, float ShiftY = 0, float ShiftZ = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Quat Rotation => new(X, Y, Z, W);
    public WindowAngle WithRotation(Quat q) => this with { X = q.x, Y = q.y, Z = q.z, W = q.w };
}

internal readonly record struct WindowRect(float X, float Y, float W, float H, WindowAngle? Angle = null, float Curvature = 0)
{
    public Vec2 Corner(int i) => new(X + ((i & 1) == 0 ? 0 : W), Y + ((i & 2) == 0 ? 0 : H));
}

internal sealed class WindowResize(WindowPlacements placements, string key, bool relative = false, string? moveKey = null)
{
    readonly WindowMove? move = moveKey == null ? null : new(placements, moveKey, key);
    int revision;
    WindowRect start, preview;
    WindowRect adjustment => placements.Get(key);
    Vec2 press;
    int corner, source = -1;
    
    double grabTime, releaseTime = double.NegativeInfinity;
    const float FadeSeconds = .16f;
    public float LeftShift => adjustment.X;
    public float RightShift => adjustment.X + adjustment.W;
    public bool Active => source >= 0 || move?.Active == true;
    public bool Highlighted { get; private set; }
    public void Cancel() { move?.Cancel(); source = -1; releaseTime = double.NegativeInfinity; Highlighted = false; }
    public WindowRect Bounds(WindowRect basis)
    {
        var rect = ResizedBounds(basis);
        Vec2 offset = move?.Offset ?? Vec2.Zero;
        return rect with { X = rect.X + offset.x, Y = rect.Y + offset.y };
    }

    public float Curvature => move?.Curvature ?? 0;
    public WindowCurve Curve(WindowRect rect) => WindowCurve.For((rect.X + rect.W / 2) * .001f, rect.W * .001f, Curvature);
    public int MoveSource => move?.Source ?? -1;
    // Both outer edges have the same depth. Keep that depth fixed as a corner changes the width.
    float EdgeDepth(float widthMm) => .00018f * Curvature * widthMm;
    public Matrix PlacedPlane(WindowRect basis, Matrix plane)
    {
        var placed = move?.Place(basis,plane) ?? plane;
        return Matrix.T(0,0,EdgeDepth(basis.W - Bounds(basis).W)) * placed;
    }
    public void DrawMove(WindowRect basis, Matrix plane) => move?.Draw(Bounds(basis), PlacedPlane(basis, plane));

    public WindowRect ResizedBounds(WindowRect basis) {
        var a = adjustment;
        float x = relative ? basis.W : 1, y = relative ? basis.H : 1;
        return new(basis.X + a.X * x, basis.Y + a.Y * y, basis.W + a.W * x, basis.H + a.H * y);
    }

    readonly ResizeOutline outline = new();

    public bool Step(WindowRect basis, Matrix plane, PanelInput input, bool rightClick, bool leftClick,
        float minWidth, float minHeight, float radius, bool aspect = false)
    {
        int currentRevision = key == "flat" ? placements.FlatRevision : placements.PanelRevision;
        if (currentRevision != revision)
        {
            Cancel();
            revision = currentRevision;
        }
        WindowRect rect = Bounds(basis);
        float Radius(WindowRect bounds) => radius * (aspect ? bounds.W / basis.W : 1);
        Matrix basePlane = plane;
        plane = PlacedPlane(basis, plane);
        Matrix inverse = plane.Inverse;
        Ray? RayAt(int i) => i switch { 0 => input.RightRay, 1 => input.LeftRay, _ => input.MouseRay };
        Vec2? Project(int i, Matrix projection, bool dragReference = false)
        {
            if (RayAt(i) is not {} ray) return null;
            var r = projection.Transform(ray);
            if (!dragReference)
            {
                if (Curve(rect).Distance(r) is not {} t) return null;
                var p = r.position + r.direction * t;
                return new(p.x * 1000, -p.y * 1000);
            }
            if (Math.Abs(r.direction.z) < .0001f) return null;
            var hit = r.position - r.direction * (r.position.z / r.direction.z);
            return new(hit.x * 1000, -hit.y * 1000);
        }
        Vec2? Point(int i) => Project(i, inverse);
        outline.Curve = Curve(rect);
        Highlighted = false;
        if (source < 0 && move?.Step(basis, rect, basePlane, Point, i => Project(i, basePlane.Inverse, dragReference: true), input, rightClick, leftClick) == true) return true;
        double now = Time.Total;
        if (!Active)
        {
            float fade = 1 - (float)(now - releaseTime) / FadeSeconds;
            int hit = -1;
            
            for (int i = 0; i < 3 && !Active; i++)
            {
                if (Point(i) is not {} p) continue;
                for (int c = 0; c < 4; c++)
                {
                    if (!ResizeOutline.Hit(rect, c, Radius(rect), p)) continue;
                    bool click = i == 0 ? rightClick : i == 1 ? leftClick : input.MouseClick;
                    if (hit < 0 || click) hit = c;
                    if (click)
                    {
                        corner = c; source = i; press = p; start = preview = rect;
                        grabTime = now;
                    }
                    break;
                }
            }
            Highlighted = hit >= 0;
            if (!Active)
            {
                if (fade > 0 && (hit < 0 || hit == corner)) outline.Preview(rect, Radius(rect), plane, corner, 1, fade * fade, false);
                else if (hit >= 0) outline.Hover(rect, hit, Radius(rect), plane);
                return false;
            }
        }
        bool held = source switch { 0 => input.RightTrigger >= .35f, 1 => input.LeftTrigger >= .35f, _ => input.MouseHeld };
        if (!held)
        {
            float x = relative ? basis.W : 1, y = relative ? basis.H : 1;
            Vec2 offset = move?.Offset ?? Vec2.Zero;
            placements.Save(key, new((preview.X - basis.X - offset.x) / x, (preview.Y - basis.Y - offset.y) / y,
                (preview.W - basis.W) / x, (preview.H - basis.H) / y));
            source = -1;
            releaseTime = now;
            outline.Curve = Curve(preview);
            outline.Preview(preview, Radius(preview), PlacedPlane(basis,basePlane), corner, 1, 1, false);
            return true;
        }
        if (Point(source) is not {} pointer) { Cancel(); return true; }
        int sx = (corner & 1) == 0 ? -1 : 1, sy = (corner & 2) == 0 ? -1 : 1;
        Vec2 delta = pointer - press;
        float width = start.W + delta.x * sx, height = start.H + delta.y * sy;
        if (aspect)
        {
            float factor = Math.Clamp((width * start.W + height * start.H) / (start.W * start.W + start.H * start.H),
                Math.Max(minWidth / start.W, minHeight / start.H), Math.Min(4 * basis.W / start.W, 4 * basis.H / start.H));
            width = start.W * factor; height = start.H * factor;
        }
        else
        {
            width = Math.Clamp(MathF.Round(width), minWidth, 3 * basis.W);
            height = Math.Clamp(MathF.Round(height), minHeight, 3 * basis.H);
        }
        Vec2 anchor = start.Corner(3 - corner);
        preview = new(anchor.x - (sx < 0 ? width : 0), anchor.y - (sy < 0 ? height : 0), width, height);
        outline.Curve = Curve(preview);
        Matrix previewPlane = Matrix.T(0,0,EdgeDepth(start.W-preview.W)) * plane;
        float gather = Math.Clamp((float)(now - grabTime) / .10f, 0, 1);
        outline.Preview(preview, Radius(preview), previewPlane, corner, gather, 1, true);
        return true;
    }
}
