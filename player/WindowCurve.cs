using StereoKit;

namespace ParallaxPlayer;

// A horizontal parabola in the same local coordinates as the window layout.
// Keeping x and y unchanged also preserves the unwrapped UI and video UVs.
internal readonly record struct WindowCurve(float Center, float K)
{
    public static WindowCurve For(float center, float width, float amount) =>
        new(center, width > 0 ? .72f * Math.Clamp(amount, 0, 1) / width : 0);

    public float Depth(float x) => K * (x - Center) * (x - Center);
    public Vec3 Bend(Vec3 p) => new(p.x, p.y, p.z + Depth(p.x));

    public Matrix Tangent(float x)
    {
        float slope = 2 * K * (x - Center);
        var m = System.Numerics.Matrix4x4.Identity;
        m.M13 = slope;
        m.M43 = Depth(x) - x * slope;
        return new Matrix(m);
    }

    public float? Distance(Ray r)
    {
        float x = r.position.x - Center;
        float a = K * r.direction.x * r.direction.x;
        float b = 2 * K * x * r.direction.x - r.direction.z;
        float c = K * x * x - r.position.z;
        float t;
        if (a < 1e-9f)
        {
            if (b <= .00001f) return null;
            t = -c / b;
        }
        else
        {
            float d = b * b - 4 * a * c;
            if (d <= 0) return null;
            float root = MathF.Sqrt(d);
            t = b >= 0 ? -2 * c / (b + root) : (root - b) / (2 * a);
        }
        return t >= 0 && float.IsFinite(t) ? t : null;
    }
}

// A vertically sliced rounded rectangle. Geometry is reused until the window or its curve changes.
internal sealed class CurvedPatch
{
    const int Segments = 48;
    readonly Mesh mesh = new();
    readonly Vertex[] vertices = new Vertex[(Segments + 1) * 2];
    (float W, float H, float R, WindowCurve Curve, bool Flip, float UvHeight) last;

    public CurvedPatch()
    {
        uint[] indices = new uint[Segments * 6];
        for (uint i = 0; i < Segments; i++)
        {
            uint j = 2 * i;
            int k = (int)i * 6;
            indices[k] = j; indices[k+1] = j+2; indices[k+2] = j+1;
            indices[k+3] = j+1; indices[k+4] = j+2; indices[k+5] = j+3;
        }
        mesh.SetVerts(vertices);
        mesh.SetInds(indices);
    }

    public Mesh Get(float w, float h, float radius, WindowCurve curve, bool flip = false, float uvHeight = 1)
    {
        if (last == (w,h,radius,curve,flip,uvHeight)) return mesh;
        last = (w,h,radius,curve,flip,uvHeight);
        for (int i = 0; i <= Segments; i++)
        {
            // Cosine spacing samples the rounded ends more densely.
            float u = (1 - MathF.Cos(MathF.PI * i / Segments)) * .5f;
            float x = (u - .5f) * w;
            float edge = Math.Max(0, Math.Abs(x) - (w / 2 - radius));
            float top = h / 2 - radius + MathF.Sqrt(Math.Max(0, radius * radius - edge * edge));
            for (int side = 0; side < 2; side++)
            {
                float y = side == 0 ? -top : top;
                vertices[i*2 + side] = new(curve.Bend(new(x,y,0)), -Vec3.Forward,
                    new Vec2(flip ? 1-u : u, .5f-y/h*uvHeight));
            }
        }
        mesh.SetVerts(vertices);
        return mesh;
    }
}
