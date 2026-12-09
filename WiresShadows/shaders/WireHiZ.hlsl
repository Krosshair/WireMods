// Wire's Shadows: the depth pyramid of what was on screen (WireOcclusion.compute builds it) and the
// test of a box against it, shared by Skip hidden pieces (WireOcclusion Test) and the batched
// pieces' own cull (WirePieceCull Cull).
#ifndef WIRE_HIZ_INCLUDED
#define WIRE_HIZ_INCLUDED

float _Reversed; // 1: depth 1 near, 0 far (D3D); 0: the other way

float Farther(float a, float b) { return _Reversed > 0.5 ? min(a, b) : max(a, b); }
float Nearer(float a, float b) { return _Reversed > 0.5 ? max(a, b) : min(a, b); }

Texture2D<float2> _HiZ;            // all levels as mips: farthest (x) and nearest (y) depth
float4 _ZB;                        // Unity's _ZBufferParams for the camera it was drawn with
uint4 _HiZInfo;                    // level 0 width, height, levels, frame

float Linear(float raw) { return 1.0 / (_ZB.z * raw + _ZB.w); }

// The farthest (x) and nearest (y) depth over a screen rect (uv), from the level where it spans
// a couple of texels, one texel more round it (the coarser levels' texels don't line up exactly).
struct HiZRegion { int4 rect; uint mip; };
HiZRegion RegionKey(float2 a, float2 b)
{
    float2 span = (b - a) * float2(_HiZInfo.xy);
    uint m = (uint)clamp(ceil(log2(max(max(span.x, span.y), 1.0))), 0.0, (float)(_HiZInfo.z - 1));
    int w = max(1, (int)(_HiZInfo.x >> m)), h = max(1, (int)(_HiZInfo.y >> m));
    HiZRegion key;
    key.rect = int4(max(0, (int)floor(a.x * w) - 1), max(0, (int)floor(a.y * h) - 1),
                   min(w - 1, (int)floor(b.x * w) + 1), min(h - 1, (int)floor(b.y * h) + 1));
    key.mip = m;
    return key;
}

float2 ReadRegion(HiZRegion key)
{
    int4 q = key.rect;
    float2 r = _HiZ.Load(int3(q.xy, key.mip));
    [loop] for (int y = q.y; y <= q.w; y++)
        [loop] for (int x = q.x + (y == q.y ? 1 : 0); x <= q.z; x++)
        {
            float2 s = _HiZ.Load(int3(x, y, key.mip));
            r = float2(Farther(r.x, s.x), Nearer(r.y, s.y));
        }
    return r;
}
// A box (world min, max) against the pyramid: 0 shown, 1 hidden, 2 off screen. Hidden when even its
// nearest corner is behind the farthest depth everywhere it could cover. vp: the view-projection the
// pyramid was drawn with (y up); focal: P[0][0], P[1][1]; move: how far the camera can be from where
// it was, so the covered area is widened by that over the distance to the nearest thing in front
// (parallax) and can't open a gap.
uint HiZAnswer(float3 mn, float3 mx, float4x4 vp, float2 focal, float move)
{
    float2 lo = 1e9, hi = -1e9;
    float boxNear = _Reversed > 0.5 ? 0.0 : 1.0;
    [unroll] for (uint k = 0; k < 8; k++)
    {
        float3 p = float3(k & 1 ? mx.x : mn.x, k & 2 ? mx.y : mn.y, k & 4 ? mx.z : mn.z);
        float4 c = mul(vp, float4(p, 1));
        if (c.w < 0.0001) { return 0; } // reaches past the camera
        float2 ndc = c.xy / c.w;
        lo = min(lo, ndc); hi = max(hi, ndc);
        boxNear = Nearer(boxNear, c.z / c.w);
    }
    lo = lo * 0.5 + 0.5; hi = hi * 0.5 + 0.5;
    if (hi.x < 0 || hi.y < 0 || lo.x > 1 || lo.y > 1) { return 2; }
    if (lo.x < 0 || lo.y < 0 || hi.x > 1 || hi.y > 1) { return 0; } // partly off screen: can't tell

    // widened twice: by the nearest thing in front over the box, then over the wider rect
    float2 a = lo, b = hi, r = 0;
    HiZRegion previous;
    previous.rect = 0; previous.mip = 0xffffffff;
    [unroll] for (uint n = 0; n < 3; n++)
    {
        HiZRegion key = RegionKey(a, b);
        // Same quantized region -> same depth -> same next expansion.
        // No reduction, ray count, or temporal cadence changes.
        if (key.mip == previous.mip && all(key.rect == previous.rect)) break;
        r = ReadRegion(key);
        if (n == 2 || move == 0.0) break;
        previous = key;
        float2 e = move / max(Linear(r.y), 0.05) * 0.5 * focal;
        a = lo - e; b = hi + e;
        if (a.x < 0 || a.y < 0 || b.x > 1 || b.y > 1) { return 0; }
    }
    bool behind = _Reversed > 0.5 ? boxNear < r.x : boxNear > r.x;
    return behind ? 1 : 0;
}

#endif
