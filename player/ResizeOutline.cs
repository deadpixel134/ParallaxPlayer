using StereoKit;

namespace ParallaxPlayer;

internal sealed class ResizeOutline
{
    internal WindowCurve Curve;
    internal const int ArcSamples = 9;
    const float GripWidth = 9, RimWidth = 1.5f;
    static float Tail(float radius) => radius == 0 ? 52 : 34;
    static float GripScale(float radius) => radius == 0 ? 1.6f : 1;
    static float GripOffset(float radius) => 18 * GripScale(radius);
    const int CapSteps = 8, GripRows = ArcSamples + 2 + 2 * CapSteps;
    const int Count = ArcSamples * 4;
    static readonly Material translucent = new(Material.Unlit.Shader)
        { FaceCull = Cull.None, Transparency = Transparency.Blend, DepthWrite = false };
    static readonly Color gripColor = new Color(1f, .933f, .725f).ToLinear();
    static readonly Color rimColor = new Color(.737f, .816f, .878f).ToLinear();

    // Each window reuses its meshes while the pointer moves.
    readonly Mesh[] grips = [new(), new(), new(), new()];
    readonly Mesh fill = new(), rim = new();
    readonly CurvedPatch curvedFill = new();
    readonly Vertex[] gripVertices = new Vertex[GripRows * 2];
    readonly Vertex[] fillVertices = new Vertex[Count + 1], rimVertices = new Vertex[Count * 2];
    readonly (float Radius, float Width)[] handles = new (float, float)[4];
    (float W, float H, float R) shape;

    static Vec2 ArcPoint(float radius, int sample, float inset)
    {
        float inner = Math.Max(0, radius - inset);
        float angle = sample * (MathF.PI / 2 / (ArcSamples - 1));
        return new(inset + inner * (1 - MathF.Cos(angle)), inset + inner * (1 - MathF.Sin(angle)));
    }

    static Vertex VertexAt(Vec2 p) => new(new Vec3(p.x * .001f, -p.y * .001f, 0), -Vec3.Forward, Vec2.Zero);

    static uint[] StripIndices(int pairs, bool closed)
    {
        uint[] indices = new uint[(closed ? pairs : pairs - 1) * 6];
        for (int i = 0; i < indices.Length / 6; i++)
        {
            uint a = (uint)(2 * i), b = (uint)(2 * ((i + 1) % pairs));
            int k = i * 6;
            indices[k] = a; indices[k + 1] = b; indices[k + 2] = a + 1;
            indices[k + 3] = a + 1; indices[k + 4] = b; indices[k + 5] = b + 1;
        }
        return indices;
    }

    static Vec2 Sample(float radius, int i, float inset) => i == 0 ? new(inset, radius + Tail(radius))
        : i == ArcSamples + 1 ? new(radius + Tail(radius), inset) : radius == 0 ? new(inset, inset) : ArcPoint(radius, i - 1, inset);

    public static bool Hit(WindowRect rect, int corner, float radius, Vec2 point)
    {
        Vec2 local = point - rect.Corner(corner);
        if ((corner & 1) != 0) local.x = -local.x;
        if ((corner & 2) != 0) local.y = -local.y;
        // Translate the entire profile outward, keeping the original corner radius.
        float offsetToStroke = GripOffset(radius);
        float midline = GripWidth * GripScale(radius) / 2;
        local += new Vec2(offsetToStroke, offsetToStroke);
        float tolerance = Math.Max(23, (offsetToStroke - midline) * 1.42f + 1);
        if (Math.Min(local.x, local.y) < -tolerance || Math.Max(local.x, local.y) > radius + Tail(radius) + tolerance)
            return false;
        float best = float.MaxValue;
        Vec2 a = Sample(radius, 0, midline);
        for (int i = 1; i <= ArcSamples + 1; i++)
        {
            Vec2 b = Sample(radius, i, midline), line = b - a;
            float squared = Vec2.Dot(line, line);
            if (squared > 0)
            {
                float t = Math.Clamp(Vec2.Dot(local - a, line) / squared, 0, 1);
                Vec2 offset = local - (a + line * t);
                float distance = Vec2.Dot(offset, offset);
                best = Math.Min(best, distance);
            }
            a = b;
        }
        return best <= tolerance * tolerance;
    }

    void Handle(WindowRect rect, int corner, float radius, Matrix plane, float width, Color color, float depth)
    {
        if (handles[corner] != (radius, width))
        {
            float half = width / 2;
            for (int row = 0; row < GripRows; row++)
            {
                int segment = Math.Clamp(row - CapSteps, 0, ArcSamples + 1);
                int cap = row - CapSteps - segment;
                float angle = Math.Abs(cap) * MathF.PI / (2 * CapSteps);
                float extent = half * MathF.Cos(angle);
                float tip = half * MathF.Sin(angle);
                Vec2 extension = cap < 0 ? new(0, tip) : new(tip, 0);
                gripVertices[2 * row] = VertexAt(Sample(radius, segment, half - extent) + extension);
                gripVertices[2 * row + 1] = VertexAt(Sample(radius, segment, half + extent) + extension);
            }
            grips[corner].SetVerts(gripVertices);
            if (handles[corner].Width == 0) grips[corner].SetInds(StripIndices(GripRows, false));
            handles[corner] = (radius, width);
        }
        Vec2 origin = rect.Corner(corner);
        float sx = (corner & 1) == 0 ? 1 : -1, sy = (corner & 2) == 0 ? 1 : -1;
        float offset = GripOffset(radius);
        origin.x -= sx * offset;
        origin.y -= sy * offset;
        grips[corner].Draw(translucent, Matrix.S(sx, sy, 1) * Matrix.T(origin.x * .001f, -origin.y * .001f, depth) * Curve.Tangent(origin.x * .001f) * plane, color);
    }

    internal void Hover(WindowRect rect, int active, float radius, Matrix plane)
    {
        for (int c = 0; c < 4; c++)
        {
            var color = c == active ? Color.White : rimColor;
            color.a = c == active ? 1 : .40f;
            Handle(rect, c, radius, plane, GripWidth * GripScale(radius), color, radius == 0 ? .0001f : .0012f);
        }
    }

    internal void Preview(WindowRect rect, float radius, Matrix plane, int active, float gather, float opacity, bool held)
    {
        if (shape != (rect.W, rect.H, radius))
        {
            fillVertices[Count] = VertexAt(new(rect.W / 2, rect.H / 2));
            for (int i = 0; i < Count; i++)
            {
                int quadrant = i / ArcSamples, sample = i % ArcSamples;
                if ((quadrant & 1) != 0) sample = ArcSamples - 1 - sample;
                for (int side = 0; side < 2; side++)
                {
                    Vec2 p = ArcPoint(radius, sample, side * RimWidth);
                    if (quadrant is 1 or 2) p.x = rect.W - p.x;
                    if (quadrant >= 2) p.y = rect.H - p.y;
                    rimVertices[2 * i + side] = VertexAt(p);
                }
                fillVertices[i] = rimVertices[2 * i];
            }
            fill.SetVerts(fillVertices);
            rim.SetVerts(rimVertices);
            if (shape.W == 0)
            {
                uint[] fan = new uint[Count * 3];
                for (uint i = 0; i < Count; i++)
                {
                    fan[3 * i] = Count; fan[3 * i + 1] = i; fan[3 * i + 2] = (i + 1) % Count;
                }
                fill.SetInds(fan);
                rim.SetInds(StripIndices(Count, true));
            }
            shape = (rect.W, rect.H, radius);
        }
        float depth = radius == 0 ? .0001f : .0012f;
        Matrix at = Matrix.T(rect.X * .001f, -rect.Y * .001f, depth) * plane;
        if (Curve.K != 0)
        {
            if (held)
            {
                float x = (rect.X + rect.W/2)*.001f;
                float y = -(rect.Y + rect.H/2)*.001f;
                curvedFill.Get(rect.W*.001f, rect.H*.001f, radius*.001f, Curve with { Center = Curve.Center - x })
                    .Draw(translucent,Matrix.T(x,y,depth)*plane,new Color(.21f,.48f,.67f,.10f));
            }
            Vec3 At(float x, float y) => plane.Transform(Curve.Bend(new(x*.001f, -y*.001f, depth)));
            for (int edgeIndex = 0; edgeIndex < 4; edgeIndex++)
            {
                var a = rect.Corner(edgeIndex);
                var b = rect.Corner(edgeIndex ^ (edgeIndex is 0 or 3 ? 1 : 2));
                for (int i = 0; i < 24; i++)
                {
                    var p = a + (b-a) * (i/24f);
                    var q = a + (b-a) * ((i+1)/24f);
                    Lines.Add(At(p.x,p.y), At(q.x,q.y), rimColor.ToGamma(), .0015f);
                }
            }
        }
        else if (held) fill.Draw(translucent, at, new Color(.21f, .48f, .67f, .10f));
        var edge = rimColor;
        edge.a = .65f * opacity;
        if (Curve.K == 0) rim.Draw(translucent, at, edge);
        for (int c = 0; c < 4; c++)
        {
            bool grabbed = c == active, fixedCorner = c == 3 - active;
            var color = grabbed ? gripColor : fixedCorner ? new Color(.22f, .68f, .85f) : rimColor;
            color.a = opacity * (grabbed ? 1 : fixedCorner ? .80f : .58f);
            Handle(rect, c, radius, plane, (grabbed ? GripWidth + 2 * gather : GripWidth) * GripScale(radius),
                color, depth + .0001f);
        }
    }
}
