// Global illumination's light at a point in the world, for every shader that needs it: the pass that
// swaps Valheim's ambient light on surfaces (sky/WireSkyApply.shader) and the particle shaders.
// SkyRuntime.Frame sets the values.
#ifndef WIRE_GI_INCLUDED
#define WIRE_GI_INCLUDED

Texture3D<float4> _WireGiR, _WireGiG, _WireGiB; // 4 rings stacked in z: x the light from all round, yzw where it leans
SamplerState sampler_linear_clamp;
Texture3D<uint> _WireGiOpen; // per cell (4 to a probe), which of the 8 probes round it it sees: WireSkyGrid, Open
float4 _WireGiRings[4]; // xyz a ring's corner in the world, w its probe spacing
float4 _WireGiCentre;   // xyz the player, w how much of Valheim's ambient light is replaced (0: GI is off)
float4 _WireGiSky;      // what an open level surface gets besides the sun
float4 _WireGiAmbient;  // Valheim's ambient light here

// The darker, the more its hue and saturation are those of Valheim's ambient light there, as bright
// as before. Walls and particles alike: without it smoke in a wooden room turns brown beside them.
float3 WireGiTinted(float3 light)
{
    const float3 grey = float3(0.2126, 0.7152, 0.0722);
    float lit = dot(light, grey);
    return lerp(light, _WireGiAmbient.rgb * (lit / max(dot(_WireGiAmbient.rgb, grey), 1e-4)), saturate(1 - lit));
}

// The probes a point sees, a bit each; 0: it is in something, or sees none
uint WireGiSees(int ring, float3 at, float cell)
{
    int3 c = (int3)floor(at / cell) & 127;
    return _WireGiOpen.Load(int4(c.x, c.y, c.z + ring * 128, 0));
}

// The open cell nearest off a surface and the probes it sees. No further out along n than one cell:
// where a slope meets a floor, further steps go up through the roof into the light outside. Past
// that, along the way to the camera, which nothing is in: what is seen has open air on that side.
uint WireGiOff(int ring, float3 at, float3 n, float cell, out float3 off)
{
    uint open = 0;
    off = at;
    [loop] for (int k = 1; k <= 2 && open == 0; k++) { off = at + n * (cell * 0.5 * k); open = WireGiSees(ring, off, cell); }
    float3 toward = _WorldSpaceCameraPos - at;
    float far = length(toward);
    toward /= max(far, 1e-4);
    // in ever longer steps: along an eave the roof can fill the cells for metres
    [loop] for (int k = 1; k <= 8 && open == 0; k++) { off = at + n * (cell * 0.5) + toward * min(cell * (k * (k + 1) / 2), far); open = WireGiSees(ring, off, cell); }
    return open;
}

// For a point in the air: how far it sees each of the eight probes round it, blended between the cells
// round the point. Taken from one cell alone, a puff's light stepped wherever it crossed into the next.
// Adds up the probes it sees; true: nothing is anywhere near, the plain blend does.
bool WireGiAir(int ring, float3 at, float w, inout float4 r, inout float4 g, inout float4 b, inout float seen)
{
    float3 c = at / (w * 0.25) - 0.5, cf = frac(c);
    int3 c0 = (int3)floor(c);
    uint open[8];
    bool clear = true;
    [unroll] for (int j = 0; j < 8; j++)
    {
        int3 cc = (c0 + int3(j & 1, (j >> 1) & 1, (j >> 2) & 1)) & 127;
        open[j] = _WireGiOpen.Load(int4(cc.x, cc.y, cc.z + ring * 128, 0));
        clear = clear && open[j] == 255;
    }
    [branch] if (clear) return true;
    float3 q = at / w - 0.5, f = frac(q);
    int3 base = (int3)floor(q), first = base - (int3)round(_WireGiRings[ring].xyz / w);
    [loop] for (int k = 0; k < 8; k++)
    {
        int3 o = int3(k & 1, (k >> 1) & 1, (k >> 2) & 1), probe = first + o;
        if (any(probe < 0) || any(probe > 31)) continue;
        float sees = 0; // (a cell inside something counts as seeing nothing: it fades in and out, no step)
        [unroll] for (int j = 0; j < 8; j++)
        {
            int3 oc = int3(j & 1, (j >> 1) & 1, (j >> 2) & 1);
            // which of that cell's eight this probe is, if any
            int3 d = base + o - (int3)floor((c0 + oc + 0.5) * 0.25 - 0.5);
            if (open[j] == 0 || any(d < 0) || any(d > 1)) continue;
            float3 t = oc ? cf : 1 - cf;
            sees += t.x * t.y * t.z * ((open[j] >> (d.x + 2 * d.y + 4 * d.z)) & 1);
        }
        if (sees <= 0) continue;
        float3 near = o ? f : 1 - f;
        float weight = (near.x * near.y * near.z + 1e-3) * sees;
        int4 texel = int4(probe.x, probe.y, ring * 32 + probe.z, 0);
        r += _WireGiR.Load(texel) * weight;
        g += _WireGiG.Load(texel) * weight;
        b += _WireGiB.Load(texel) * weight;
        seen += weight;
    }
    return false;
}

// The light from the finest ring that holds a point, blended into the next over its last 4 probes.
// n: which way is off a surface. dir: which way it faces (0: light from all
// round). air: the point is out in the air, not on a surface. Returns how much of it any ring covers.
float WireGiRead(float3 at, float3 n, float3 dir, bool air, out float3 light)
{
    float3 sum = 0;
    float left = 1;
    [loop] for (int i = 0; i < 4 && left > 0; i++)
    {
        float w = _WireGiRings[i].w;
        float3 room = 15 * w - abs(at - _WireGiCentre.xyz);
        float share = saturate(min(room.x, min(room.y, room.z)) / (4 * w));
        if (share <= 0) continue;
        float3 off = at;
        uint open = 255;
        float4 r = 0, g = 0, b = 0;
        float seen = 0;
        bool clear = false;
        if (air) clear = WireGiAir(i, at, w, r, g, b, seen);
        // on a surface, or in the air but inside something: the open cell nearest
        [branch] if (!clear && seen == 0) open = WireGiOff(i, at, n, w * 0.25, off);
        // some of the eight round it are past a wall: only the others, weighted as the blend would
        [branch] if (seen == 0 && open != 0 && open != 255)
        {
            float3 q = off / w - 0.5, f = frac(q);
            int3 base = (int3)floor(q) - (int3)round(_WireGiRings[i].xyz / w);
            [unroll] for (int k = 0; k < 8; k++)
            {
                int3 o = int3(k & 1, (k >> 1) & 1, (k >> 2) & 1), probe = base + o;
                if (((open >> k) & 1) == 0 || any(probe < 0) || any(probe > 31)) continue;
                float3 part = o ? f : 1 - f;
                float weight = part.x * part.y * part.z + 1e-3;
                int4 texel = int4(probe.x, probe.y, i * 32 + probe.z, 0);
                r += _WireGiR.Load(texel) * weight;
                g += _WireGiG.Load(texel) * weight;
                b += _WireGiB.Load(texel) * weight;
                seen += weight;
            }
        }
        if (seen > 0) { r /= seen; g /= seen; b /= seen; }
        else
        {
            float3 p = clamp((off - _WireGiRings[i].xyz) / w, 0.5, 31.5);
            float3 uv = float3(p.xy / 32, (i * 32 + p.z) / 128.0);
            r = _WireGiR.SampleLevel(sampler_linear_clamp, uv, 0);
            g = _WireGiG.SampleLevel(sampler_linear_clamp, uv, 0);
            b = _WireGiB.SampleLevel(sampler_linear_clamp, uv, 0);
        }
        sum += max(0, float3(r.x + 2 * dot(r.yzw, dir), g.x + 2 * dot(g.yzw, dir), b.x + 2 * dot(b.yzw, dir))) * (share * left);
        left *= 1 - share;
    }
    light = sum / max(1 - left, 1e-4);
    return 1 - left;
}

// a point on a surface
float WireGiArrives(float3 at, float3 n, float3 dir, out float3 light) { return WireGiRead(at, n, dir, false, light); }

// For particles, in place of Valheim's ambient light. Smoke and mist scatter light from every side, so
// they get the light from all round. From inside something, the step out goes toward the camera: what
// is seen has open air on that side.
float3 WireGiAround(float3 at, float3 valheims)
{
    [branch] if (_WireGiCentre.w <= 0) return valheims;
    float3 toward = _WorldSpaceCameraPos - at;
    float3 light;
    float share = WireGiRead(at, toward / max(1, length(toward)), 0, true, light);
    return lerp(valheims, WireGiTinted(lerp(_WireGiSky.rgb, light, share)), _WireGiCentre.w);
}

// Unity's probe light holds Valheim's ambient light and also the lamps too far down its list to light
// on their own: only the ambient is replaced.
float3 WireGiSwap(float3 at, float3 probes, float3 valheims)
{
    return max(0, probes + WireGiAround(at, valheims) - valheims);
}
#endif
