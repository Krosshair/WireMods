// Global illumination's light at a point in the world, for every shader that needs it: the pass that
// swaps Valheim's ambient light on surfaces (sky/WireSkyApply.shader) and the particle shaders.
// SkyRuntime.Frame sets the values.
#ifndef WIRE_GI_INCLUDED
#define WIRE_GI_INCLUDED

Texture3D<float4> _WireGiR, _WireGiG, _WireGiB; // 4 rings stacked in z: x the light from all round, yzw where it leans
SamplerState sampler_linear_clamp;
float4 _WireGiRings[4]; // xyz a ring's corner in the world, w its probe spacing
float4 _WireGiCentre;   // xyz the player, w how much of Valheim's ambient light is replaced (0: GI is off)
float4 _WireGiSky;      // what an open level surface gets besides the sun
float4 _WireGiAmbient;  // Valheim's ambient light here

// Light tinted toward the colour of Valheim's ambient light there (bluish), as bright as before: half
// way at that light's brightness, more the darker it is, wholly in the dark, and none from twice it.
// The light only, before the surface's own colour: so a thing is never bluer than Valheim shows it in
// its own shade. Walls and particles alike: without it smoke turns brown beside them.
float3 WireGiTinted(float3 light)
{
    const float3 grey = float3(0.2126, 0.7152, 0.0722);
    float usual = max(dot(_WireGiAmbient.rgb, grey), 1e-4), lit = dot(light, grey);
    return lerp(light, _WireGiAmbient.rgb * (lit / usual), saturate(1 - 0.5 * lit / usual));
}

// One colour of a probe as a face turned dir gets it: x from all round, yzw where it leans. Read in a
// straight line, a face turned away from a strong lean came out black; this curve (Geomerics' reading of
// a first-order probe) keeps the same light over all faces and never goes below nothing. dir shorter
// than 1 leans that much less.
float WireGiLeaned(float4 v, float3 dir)
{
    float lean = length(v.yzw), turn = length(dir);
    if (v.x <= 0 || lean <= 0 || turn <= 0) return max(0, v.x);
    float r = saturate(lean / v.x), q = saturate(0.5 + 0.5 * dot(v.yzw / lean, dir / turn)), p = 1 + 2 * r, a = (1 - r) / (1 + r);
    return lerp(v.x, v.x * (a + (1 - a) * (p + 1) * pow(max(q, 1e-5), p)), min(turn, 1));
}

float3 WireGiFacing(float4 r, float4 g, float4 b, float3 dir)
{
    return float3(WireGiLeaned(r, dir), WireGiLeaned(g, dir), WireGiLeaned(b, dir));
}

// per cell (4 to a probe), which of the 8 probes round it get there, and above those 8 bits whether
// something is drawn between it and the next cell along x, y, z (WireSkyGrid, Open)
Texture3D<uint> _WireGiMasks;
Texture3D<uint> _WireGiShut; // the same borrowed from next door, for cells shut in on their own

StructuredBuffer<uint> _WireGiLinks; // between which neighbouring cells something stands (WireSkyFill)
float4 _WireGiCells[4];              // xyz a ring's cells, w its first word in the grid's own list

// Whether the way from one cell to another is clear, a step at a time, x first or z first.
bool WireGiJoined(int ring, int3 from, int3 to)
{
    int3 size = (int3)_WireGiCells[ring].xyz;
    [loop] for (int order = 0; order < 2; order++)
    {
        int3 p = from;
        bool clear = true;
        [loop] for (int s = 0; s < 3 && clear; s++)
        {
            int axis = order == 0 ? s : 2 - s;
            int3 one = int3(axis == 0, axis == 1, axis == 2);
            [loop] while (clear && dot(p, one) != dot(to, one))
            {
                int step_ = dot(to - p, one) > 0 ? 1 : -1;
                int3 low = ((p + one * min(step_, 0)) % size + size) % size;
                uint i = low.x + size.x * (low.y + size.y * low.z);
                clear = !((_WireGiLinks[(uint)_WireGiCells[ring].w * 2 + (i >> 3)] >> ((i & 7) * 4 + axis)) & 1);
                p += one * step_;
            }
        }
        if (clear) return true;
    }
    return false;
}

// Probes added up by weight: their three colours and the weight. Which way a face is turned is read
// once off the sum, not off every probe (that was a third of the pass).
struct WireGiSum { float4 r, g, b; float seen; };
// what the probes on the surface's own side of it gave, apart (WireGiProbes adds to it)
static WireGiSum wireGiFront;
// a surface's probe holding no more than this is left out
static float wireGiFloor = 0;
// set while filling in what would otherwise be black: those reads go by the cells' own masks alone
static bool wireGiFilling = false;
// set to judge walls from another cell than the surface's own
static int3 wireGiFrom;
static bool wireGiElsewhere = false;

// Which of the eight cells from c0 on are reached from a cell by links nothing drawn crosses, a bit each.
// Their links come with their masks and the reach spreads between them; walking to each apart cost
// milliseconds.
uint WireGiReach(int ring, int3 home, int3 c0, uint cells[8])
{
    int3 start = clamp(home, c0, c0 + 1);
    if (any(start != home) && !WireGiJoined(ring, home, start)) return 0;
    uint x = 0, y = 0, z = 0; // bit j: the way from cell j to the next one along that axis is clear
    [unroll] for (int j = 0; j < 8; j++)
    {
        x |= (~(cells[j] >> 8) & 1) << j;
        y |= (~(cells[j] >> 9) & 1) << j;
        z |= (~(cells[j] >> 10) & 1) << j;
    }
    x &= 0x55; y &= 0x33; z &= 0x0f;
    int3 d = start - c0;
    uint reach = 1u << (d.x + 2 * d.y + 4 * d.z);
    [unroll] for (int k = 0; k < 3; k++)
    {
        reach |= ((reach & x) << 1) | ((reach >> 1) & x);
        reach |= ((reach & y) << 2) | ((reach >> 2) & y);
        reach |= ((reach & z) << 4) | ((reach >> 4) & z);
    }
    return reach;
}

// The surface's own cell: the one half a cell off it, stepped on until its middle is in front
int3 WireGiHome(float3 surface, float3 n, float cell)
{
    int3 home = (int3)floor((surface + n * (cell * 0.5)) / cell);
    float3 an = abs(n);
    if (dot((home + 0.5) * cell - surface, n) <= 0)
        home += an.y >= an.x && an.y >= an.z ? int3(0, sign(n.y), 0) : an.x >= an.z ? int3(sign(n.x), 0, 0) : int3(0, 0, sign(n.z));
    return home;
}

// How much of each of the eight cells a surface gets to. Judged from its own cell alone, the answer
// changed all at once from one cell to the next, which drew a bumpy floor in squares. So the four
// cells round the point along the surface each answer, by how near they are, where nothing stands
// between them and its own: walls still part them.
void WireGiReached(int ring, int3 home, float3 surface, float3 n, float cell, int3 c0, uint cells[8], out float4 below, out float4 above)
{
    float3 an = abs(n);
    int d = an.x >= an.y && an.x >= an.z ? 0 : an.y >= an.z ? 1 : 2;
    int3 one = d == 0 ? int3(0, 1, 0) : int3(1, 0, 0), two = d == 2 ? int3(0, 1, 0) : int3(0, 0, 1);
    float3 p = surface / cell - 0.5;
    int3 low = (int3)floor(p);
    float u = dot(p - low, (float3)one), v = dot(p - low, (float3)two);
    int3 first = home * (1 - one - two) + low * (one + two);
    uint own = WireGiReach(ring, home, c0, cells);
    below = 0; above = 0;
    [loop] for (int k = 0; k < 4; k++)
    {
        int3 from = first + one * (k & 1) + two * (k >> 1);
        float share = (k & 1 ? u : 1 - u) * (k >> 1 ? v : 1 - v);
        uint reach = any(from != home) && WireGiJoined(ring, home, from) ? WireGiReach(ring, from, c0, cells) : own;
        below += share * (float4)((reach >> uint4(0, 1, 2, 3)) & 1);
        above += share * (float4)((reach >> uint4(4, 5, 6, 7)) & 1);
    }
}

// The light of the eight probes round a point, each blended by where it is and by how much of the cells
// round the point its light gets to: it fades from cell to cell, and stops where something stands
// between. on: a surface at "surface" facing n, which only cells in front of it may speak for. Only
// cells with nothing between them and the surface's own (a point in the air: its own) count.
void WireGiProbes(int ring, bool shut, float3 at, bool on, float3 surface, float3 n, float w, inout WireGiSum all)
{
    float cell = w * 0.25;
    float3 c = at / cell - 0.5, cf = frac(c);
    int3 c0 = (int3)floor(c);
    float3 q = at / w - 0.5, f = frac(q);
    int3 base = (int3)floor(q), first = base - (int3)round(_WireGiRings[ring].xyz / w);
    if (any(first < 0) || any(first > 30)) return;
    uint open[8];
    int3 home = WireGiHome(surface, n, cell);
    if (wireGiElsewhere) home = wireGiFrom;
    [unroll] for (int j = 0; j < 8; j++)
    {
        int3 in_ = (c0 + int3(j & 1, (j >> 1) & 1, (j >> 2) & 1)) & 127;
        int4 from = int4(in_.x, in_.y, in_.z + ring * 128, 0);
        open[j] = shut ? _WireGiShut.Load(from) : _WireGiMasks.Load(from);
    }
    float4 near = 1, far = 1;
    if (!wireGiFilling)
    {
        if (on && !wireGiElsewhere) WireGiReached(ring, home, surface, n, cell, c0, open, near, far);
        else // (a point in the air: from its own cell)
        {
            uint reach = WireGiReach(ring, home, c0, open);
            near = (float4)((reach >> uint4(0, 1, 2, 3)) & 1);
            far = (float4)((reach >> uint4(4, 5, 6, 7)) & 1);
        }
    }
    [unroll] for (int j = 0; j < 8; j++)
    {
        int3 cc = c0 + int3(j & 1, (j >> 1) & 1, (j >> 2) & 1);
        open[j] = on && dot((cc + 0.5) * cell - surface, n) <= 0 || (j < 4 ? near[j & 3] : far[j & 3]) <= 0 ? 0 : open[j] & 255;
        // a cell's eight are the probes round its own corner: renamed to the probes round this point
        int3 s = base - (int3)floor((cc + 0.5) * 0.25 - 0.5);
        uint m = open[j];
        if (s.x != 0) m = s.x > 0 ? (m >> 1) & 0x55 : (m << 1) & 0xAA;
        if (s.y != 0) m = s.y > 0 ? (m >> 2) & 0x33 : (m << 2) & 0xCC;
        if (s.z != 0) m = s.z > 0 ? (m >> 4) & 0x0F : (m << 4) & 0xF0;
        open[j] = m;
    }
    // how much each cell counts here, and the eight's bits side by side
    float3 lo = 1 - cf;
    float4 four = float4(lo.x * lo.y, cf.x * lo.y, lo.x * cf.y, cf.x * cf.y), under = four * lo.z * near, over = four * cf.z * far;
    uint4 below = uint4(open[0], open[1], open[2], open[3]), above = uint4(open[4], open[5], open[6], open[7]);
    [loop] for (int k = 0; k < 8; k++)
    {
        int3 o = int3(k & 1, (k >> 1) & 1, k >> 2), probe = first + o;
        float sees = dot(under, (float4)((below >> k) & 1)) + dot(over, (float4)((above >> k) & 1));
        if (sees <= 0) continue;
        float3 part = o ? f : 1 - f;
        float weight = (part.x * part.y * part.z + 1e-3) * sees;
        int3 kept = (base + o) & 31;   // stored by place in the world, so a step only writes what came in
        int4 texel = int4(kept.x, kept.y, ring * 32 + kept.z, 0);
        float4 r = _WireGiR.Load(texel), g = _WireGiG.Load(texel), b = _WireGiB.Load(texel);
        if (r.x < 0 || on && r.x + g.x + b.x <= wireGiFloor) continue;
        all.r += r * weight; all.g += g * weight; all.b += b * weight; all.seen += weight;
        if (on && dot((base + o + 0.5) * w - surface, n) > 0)
        {
            wireGiFront.r += r * weight; wireGiFront.g += g * weight; wireGiFront.b += b * weight;
            wireGiFront.seen += weight;
        }
    }
}

// the light of the last WireGiRead before a face is turned to it (weight 1), over the same rings
static WireGiSum wireGiShape;

// what probes added up give a face turned dir
float3 WireGiTurned(WireGiSum all, float3 dir)
{
    float one = 1 / max(all.seen, 1e-6);
    return WireGiFacing(all.r * one, all.g * one, all.b * one, dir);
}

// The light from the finest ring that holds a point, blended into the next over its last 4 probes.
// n: which way is off a surface. dir: which way it faces (0: light from all round). dir2 is a second
// way, read off the same probes into light2. on: a surface, not a point in the air. Returns how much of
// it any ring covers.
float WireGiRead(float3 at, float3 n, float3 dir, float3 dir2, bool on, out float3 light, out float3 light2)
{
    float3 sum = 0, sum2 = 0;
    float left = 1;
    wireGiShape = (WireGiSum)0;
    [loop] for (int i = 0; i < 4 && left > 0; i++)
    {
        float w = _WireGiRings[i].w;
        float3 room = 15 * w - abs(at - _WireGiCentre.xyz);
        float share = saturate(min(room.x, min(room.y, room.z)) / (4 * w));
        if (share <= 0) continue;
        WireGiSum got = (WireGiSum)0;
        wireGiFront = (WireGiSum)0;
        // Every ring reads the same way, each with probes and cells twice the size of the one before.
        // A surface is read a cell off itself, further out only where nothing gets there.
        [loop] for (int k = 1; k <= (on ? 3 : 1) && got.seen <= 0; k++)
            WireGiProbes(i, false, on ? at + n * (w * 0.125 * (k + 1)) : at, on, at, n, w, got);
        // a crevice no probe gets into: what the cells beside it get, not black
        wireGiFilling = true;
        if (got.seen <= 0 && on) WireGiProbes(i, true, at + n * (w * 0.125), on, at, n, w, got);
        wireGiFilling = false;
        // Lit only from behind (a dim probe indoors, through a seam): read further out, where a probe
        // on the surface's own side gets there, as far as the way out is clear and no further than the finest
        // probes stand apart (further is across a room). Walls are judged from where it reads.
        if (got.seen > 0 && wireGiFront.seen <= 0 && on)
        {
            WireGiSum unused = (WireGiSum)0;
            // (from the surface's own cell, or, where that one is behind a bump, from the air toward the viewer)
            int3 home = WireGiHome(at, n, w * 0.25);
            int3 seenFrom = (int3)floor((at + normalize(_WorldSpaceCameraPos - at) * (w * 0.25)) / (w * 0.25));
            wireGiElsewhere = true;
            [loop] for (int k = 3; k <= 8 && wireGiFront.seen <= 0; k++)
            {
                float3 out_ = at + n * min(w * 0.125 * k, _WireGiRings[0].w);
                wireGiFrom = (int3)floor(out_ / (w * 0.25));
                if (!WireGiJoined(i, home, wireGiFrom) && !WireGiJoined(i, seenFrom, wireGiFrom)) break; // a roof or a wall in the way
                WireGiProbes(i, false, out_, on, at, n, w, unused);
            }
            wireGiElsewhere = false;
            if (wireGiFront.seen > 0) got = wireGiFront;
        }
        float3 facing = WireGiTurned(got, dir), facing2 = WireGiTurned(got, dir2);
        WireGiSum used = got;
        // Still black (a sliver where two models run into each other): what lights the air toward the
        // viewer, who sees it, so no wall is in between (never past them). Only light the screen can tell from black.
        float black = 3.0 / (255 * 12.92);
        if (on ? dot(facing, 1) < black : got.seen <= 0) // (a point in the air: only from inside something)
        {
            float3 view = normalize(_WorldSpaceCameraPos - at);
            WireGiSum lent = (WireGiSum)0;
            float far = length(_WorldSpaceCameraPos - at);
            wireGiFloor = black;
            wireGiFilling = true;
            [loop] for (int k = 2; k <= 8 && lent.seen <= 0; k += 2)
                WireGiProbes(i, false, at + view * min(w * 0.125 * k, far), on, at, n, w, lent);
            wireGiFloor = 0;
            wireGiFilling = false;
            if (lent.seen > 0) { facing = WireGiTurned(lent, dir); facing2 = WireGiTurned(lent, dir2); used = lent; }
        }
        sum += facing * (share * left);
        sum2 += facing2 * (share * left);
        float part = share * left / max(used.seen, 1e-6);
        wireGiShape.r += used.r * part; wireGiShape.g += used.g * part; wireGiShape.b += used.b * part;
        left *= 1 - share;
    }
    float whole = 1 / max(1 - left, 1e-4);
    wireGiShape.r *= whole; wireGiShape.g *= whole; wireGiShape.b *= whole; wireGiShape.seen = 1;
    light = sum / max(1 - left, 1e-4);
    light2 = sum2 / max(1 - left, 1e-4);
    return 1 - left;
}

// a point on a surface
float WireGiArrives(float3 at, float3 n, float3 dir, float3 mirror, out float3 light, out float3 mirrored)
{
    return WireGiRead(at, n, dir, mirror, true, light, mirrored);
}

// For particles, in place of Valheim's ambient light: the light from all round, leaning by the sprite's
// normal n, so the side toward the brighter light is the lighter one. Only the part of n across the
// view counts: a sprite as a whole is no brighter or darker for it. From inside something, the step out
// goes toward the camera: what is seen has open air on that side.
float3 WireGiAround(float3 at, float3 n, float3 valheims)
{
    [branch] if (_WireGiCentre.w <= 0) return valheims;
    float3 toward = _WorldSpaceCameraPos - at;
    float3 eye = normalize(toward), light, unused;
    float share = WireGiRead(at, 0, n - eye * dot(n, eye), 0, false, light, unused);
    float3 lit = lerp(_WireGiSky.rgb, light, share);
    return lerp(valheims, WireGiTinted(lit), _WireGiCentre.w);
}

#endif
