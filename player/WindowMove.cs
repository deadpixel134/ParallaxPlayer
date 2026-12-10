using StereoKit;

namespace ParallaxPlayer;

internal sealed class WindowMove(WindowPlacements placements, string key, string sizeKey)
{
    static readonly Mesh gripBar = Mesh.GenerateRoundedCube(new Vec3(.120f, .009f, .008f), .004f);
    int source = -1;
    Vec2 press, initial, offset;
    WindowAngle? angle;
    float curvature;
    public float Curvature => Active ? curvature : placements.Get(key).Curvature;
    bool keepAngle, gripping, rebaseTravel;
    Matrix wristStart, panelStart;
    Vec3 handStart;
    public int Source => source;
    bool hover, resetHover;
    float resetEmphasis;
    public bool Active => source >= 0;
    public Vec2 Offset => Active ? offset : new(placements.Get(key).X, placements.Get(key).Y);
    WindowAngle? Angle => Active ? angle : placements.Get(key).Angle;

    // Rotate after applying the layout scale, about the moved window's centre.
    internal Matrix Place(WindowRect basis, Matrix plane)
    {
        if (Angle is not {} a) return plane;
        Vec3 center = CenterMetres(basis) + new Vec3((Offset.x + a.PivotX) * .001f, -(Offset.y + a.PivotY) * .001f, 0);
        return Matrix.T(-center) * Matrix.S(plane.Scale) * Matrix.R(a.Rotation) *
            Matrix.TR(plane.Transform(center + new Vec3(a.ShiftX,a.ShiftY,a.ShiftZ)), plane.Rotation);
    }

    static Vec3 CenterMetres(WindowRect rect) => new((rect.X + rect.W / 2) * .001f, -(rect.Y + rect.H / 2) * .001f, 0);

    public void Cancel() { source = -1; keepAngle = gripping = rebaseTravel = false; hover = resetHover = false; resetEmphasis = 0; }

    static Vec2 Center(WindowRect rect) => new(rect.X + rect.W / 2, rect.Y + rect.H + 28);

    public static bool Near(WindowRect rect, Vec2 p)
    {
        Vec2 delta = p - Center(rect);
        return Math.Abs(delta.x) <= ResetX + 20 && Math.Abs(delta.y) <= 45;
    }

    bool Changed => placements.Get(key) != default || placements.Get(sizeKey) != default;
    internal const float ResetX = 90;

    public void Draw(WindowRect rect, Matrix plane)
    {
        if (!Active && !hover) { resetEmphasis = 0; return; }
        Vec2 center = Center(rect);
        Color color = Active ? new Color(1, .85f, .55f) : Color.White;
        gripBar.Draw(Material.Unlit, Matrix.T(center.x * .001f, -center.y * .001f, .002f) * plane, color.ToLinear());
        if (!Changed && (!Active || offset.x == 0 && offset.y == 0 && curvature == 0)) return;
        center.x += ResetX;
        float target = resetHover && !Active ? 1 : 0;
        resetEmphasis += (target - resetEmphasis) * (1 - MathF.Exp(-22 * Time.Stepf));
        float diameterMm = 20 + (32 - 20) * resetEmphasis;
        float scale = diameterMm / 36f;
        var curve = WindowCurve.For((rect.X + rect.W/2)*.001f, rect.W*.001f, Curvature);
        Matrix icon = Matrix.S(scale) * Matrix.T(center.x * .001f, -center.y * .001f, .003f) * curve.Tangent(center.x*.001f) * plane;
        Mesh.Sphere.Draw(Material.Unlit, Matrix.S(.036f, .036f, .004f) * icon, new Color(.12f, .66f, .33f).ToLinear());
        Vec3 Point(float x, float y) => icon.Transform(new Vec3(x * .001f, -y * .001f, .003f));
        Vec3 previous = Point(9, 0);
        for (int i = 1; i <= 16; i++)
        {
            float angle = i * MathF.PI * 1.8f / 16;
            Vec3 next = Point(9 * MathF.Cos(angle), 9 * MathF.Sin(angle));
            Lines.Add(previous, next, Color.White, .002f * scale);
            previous = next;
        }
        Lines.Add(previous, Point(1, -6), Color.White, .002f * scale);
        Lines.Add(previous, Point(8, -12), Color.White, .002f * scale);
    }

    static WindowAngle AdjustDistance(WindowAngle placement, Matrix plane, Vec3 center, float stick)
    {
        var fromHead = center - Input.Head.position;
        float distance = fromHead.Magnitude;
        if (distance < .0001f) return placement;
        float step = MathF.CopySign((Math.Abs(stick) - .15f) / .85f, stick) * Time.Stepf;
        // A window already outside the range can be moved back without snapping to a limit.
        step = Math.Clamp(step, Math.Min(0, .40f - distance), Math.Max(0, 6f - distance));
        var inverse = plane.Inverse;
        var shift = inverse.Transform(center + fromHead * (step / distance)) - inverse.Transform(center);
        return placement with { ShiftX = placement.ShiftX + shift.x,
            ShiftY = placement.ShiftY + shift.y, ShiftZ = placement.ShiftZ + shift.z };
    }

    public bool Step(WindowRect basis, WindowRect rect, Matrix plane, Func<int, Vec2?> point, Func<int, Vec2?> travel, PanelInput input, bool rightClick, bool leftClick)
    {
        hover = resetHover = false;
        if (!Active)
        {
            Vec2 center = Center(rect);
            for (int i = 0; i < 3; i++)
            {
                if (point(i) is not {} p || !Near(rect, p)) continue;
                float dx = Math.Abs(p.x - center.x), dy = Math.Abs(p.y - center.y);
                hover = true;
                var resetDelta = p - center - new Vec2(ResetX, 0);
                bool onReset = Changed && Vec2.Dot(resetDelta, resetDelta) <= 20 * 20;
                resetHover |= onReset;
                if (!(i == 0 ? rightClick : i == 1 ? leftClick : input.MouseClick)) continue;
                if (onReset)
                {
                    placements.ResetWindow(sizeKey, key);
                    Cancel();
                    return true;
                }
                if (dx > 74 || dy > 22) continue;
                if (travel(i) is not {} start) continue;
                curvature = Curvature;
                angle = Angle;
                if (angle is {} saved)
                {
                    // A corner resize may have moved the centre since the last grab.
                    // Rebase the pivot without changing the visible pose before rotating.
                    var centerMetres = CenterMetres(rect);
                    var shift = plane.Inverse.Transform(Place(basis,plane).Transform(centerMetres)) - centerMetres;
                    angle = saved with {
                        PivotX = rect.X + rect.W/2 - basis.X - basis.W/2 - Offset.x,
                        PivotY = rect.Y + rect.H/2 - basis.Y - basis.H/2 - Offset.y,
                        ShiftX = shift.x, ShiftY = shift.y, ShiftZ = shift.z
                    };
                }
                initial = offset = Offset;
                source = i;
                press = start;
                break;
            }
            if (!Active) return false;
        }
        bool held = source switch { 0 => input.RightTrigger >= .35f, 1 => input.LeftTrigger >= .35f, _ => input.MouseHeld };
        Controller? controller = source switch { 0 => input.Right, 1 => input.Left, _ => null };
        if (held && controller is {} owner)
        {
            float stick = PanelInput.SeekAxis(owner.stick.x, Backend.XRType == BackendXRType.OpenXR);
            if (Math.Abs(stick) >= Math.Abs(owner.stick.y) && Math.Abs(stick) > .15f)
                curvature = Math.Clamp(curvature + Math.Sign(stick) * (Math.Abs(stick) - .15f) * Time.Stepf, 0, 1);
        }
        Vec2 before = offset;
        WindowAngle pivot = angle ?? new WindowAngle(0, 0, 0, 1,
            rect.X + rect.W / 2 - basis.X - basis.W / 2 - before.x,
            rect.Y + rect.H / 2 - basis.Y - basis.H / 2 - before.y);
        bool squeeze = controller is {} hand && hand.grip >= (gripping ? .35f : .72f);
        if (squeeze && held && controller is {} wrist)
        {
            var rotation = Matrix.R(wrist.pose.orientation);
            var position = plane.Inverse.Transform(wrist.pose.position);
            if (!gripping)
            {
                wristStart = rotation;
                panelStart = Matrix.R(Place(basis, plane).Rotation);
                handStart = position;
                initial = offset;
            }
            var delta = position - handStart;
            offset = initial + new Vec2(delta.x, -delta.y) * 1000;
            var relative = panelStart * wristStart.Inverse * rotation * Matrix.R(plane.Rotation).Inverse;
            angle = pivot.WithRotation(relative.Rotation);
            gripping = keepAngle = rebaseTravel = true;
        }
        else if (held || !gripping && !rebaseTravel)
        {
            gripping = false;
            if (travel(source) is {} pointer)
            {
                if (rebaseTravel) { initial = offset; press = pointer; rebaseTravel = false; }
                offset = initial + pointer - press;
            }
            if (!keepAngle && source != 2)
            {
                var moved = rect with { X = rect.X + offset.x - before.x, Y = rect.Y + offset.y - before.y };
                Vec3 center = CenterMetres(moved);
                Vec3 direction = Place(basis, plane).Transform(center) - Input.Head.position;
                if (direction.MagnitudeSq > .000001f)
                    angle = pivot.WithRotation((Matrix.R(Quat.LookDir(direction)) * Matrix.R(plane.Rotation).Inverse).Rotation);
            }
        }
        if (held && controller is {} movingHand && Math.Abs(movingHand.stick.y) > .15f &&
            Math.Abs(movingHand.stick.y) > Math.Abs(movingHand.stick.x))
        {
            var center = CenterMetres(rect) + new Vec3(offset.x - before.x, before.y - offset.y, 0) * .001f;
            var world = Place(basis, plane).Transform(center);
            angle = AdjustDistance(angle ?? pivot, plane, world, movingHand.stick.y);
        }
        if (!held)
        {
            placements.Save(key, new(offset.x, offset.y, 0, 0, angle, curvature));
            Cancel();
        }
        return true;
    }
}
