#include "stereokit.hlsli"
//--name = parallax/video
//--movie = black
// projection, layout, swap, forced eye (-1 uses the XR view)
float4 mode;
// reciprocal packed width and height, left and right horizontal eye-UV offsets
float4 sampleInfo;
float menuShade;
// Equidistant lens half-FOV in radians and centered circle radii in eye UV.
float4 lens;
Texture2D movie : register(t0);
SamplerState movie_s : register(s0);

struct Vertex {
    float4 pos : SV_POSITION;
    float3 normal : NORMAL;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
};
struct Fragment {
    float4 pos : SV_POSITION;
    float3 ray : TEXCOORD0;
    float2 uv : TEXCOORD1;
    uint eye : SV_RenderTargetArrayIndex;
};
Fragment vs(Vertex v, uint instance : SV_InstanceID) {
    Fragment o;
    o.eye = instance % sk_view_count;
    float4x4 world = sk_inst[instance / sk_view_count].world;
    float4 p = mul(float4(v.pos.xyz, 1), world);
    if (mode.x > 0.5) {
        // An equirectangular recording has a fixed optical center. Each eye
        // follows head rotation without introducing six-DoF parallax.
        p.xyz = mul(float4(v.pos.xyz, 0), world).xyz + sk_camera_pos[o.eye].xyz;
    }
    o.pos = mul(p, sk_viewproj[o.eye]);
    o.ray = v.pos.xyz;
    // StereoKit's stock quad faces -Z. The screen is seen from +Z.
    o.uv = float2(1-v.uv.x, v.uv.y);
    return o;
}
float3 linearize(float3 s) {
    return lerp(s / 12.92, pow(max((s + 0.055) / 1.055, 0), 2.4), step(0.04045, s));
}
float4 ps(Fragment i) : SV_TARGET {
    const float pi = 3.14159265359;
    float2 uv = i.uv;
    float lensIndex = 0;
    if (mode.x > 0.5) {
        float3 ray = normalize(i.ray);
        if (mode.x < 1.5 && ray.z > 0.0) return float4(0,0,0,1);
        if (mode.x > 2.5) {
            // An opposed pair stores forward and rear hemispheres, shared by both eyes.
            if (mode.x > 3.5 && ray.z > 0) {
                if (mode.y < .5) return float4(0,0,0,1);
                lensIndex = 1;
                ray = float3(-ray.x,ray.y,-ray.z);
            }
            float radial = length(ray.xy);
            float theta = atan2(radial,-ray.z);
            if (theta > lens.x) return float4(0,0,0,1);
            uv = .5 + float2(ray.x,-ray.y) * (theta / (max(radial,1e-8)*lens.x)) * lens.yz;
        } else uv = float2(0.5 + atan2(ray.x, -ray.z) / (mode.x < 1.5 ? pi : 2*pi),
                    0.5 - asin(clamp(ray.y,-1,1)) / pi);
    }
    float eye = mode.w < 0 ? (i.eye + sk_eye_offset) : mode.w;
    // Uniform longitude shift is a yaw rotation of the whole equirectangular eye.
    uv.x += eye < 0.5 ? sampleInfo.z : sampleInfo.w;
    if (mode.x > .5 && mode.x < 1.5 && (uv.x < 0 || uv.x > 1)) return float4(0,0,0,1);
    if (mode.x > 1.5 && mode.x < 2.5) uv.x = frac(uv.x);
    float2 scale = float2(mode.y == 1 ? 0.5 : 1, mode.y == 2 ? 0.5 : 1);
    float2 margin = 0.5 * sampleInfo.xy / scale;
    uv = clamp(uv, margin, 1 - margin);
    float sourceIndex = mode.x > 3.5 ? lensIndex : eye;
    float storedEye = mode.z > 0.5 ? 1-sourceIndex : sourceIndex;
    uv = uv * scale + storedEye * (1-scale);
    return float4(linearize(movie.Sample(movie_s, uv).rgb) * (1-menuShade), 1);
}
