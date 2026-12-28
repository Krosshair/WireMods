// Whether a lamp's light reaches a point in the air, by the shadow cubes the mod keeps for it
// (global illumination hands them over), for the particle shaders Unity lights.
#ifndef WIRE_LAMP_SHADOW_INCLUDED
#define WIRE_LAMP_SHADOW_INCLUDED

// 2 entries a lamp: drawn from and 1 / range; cube, tier (-1: none)
StructuredBuffer<float4> _WireGiMaps;
int _WireGiLampCount;
TextureCubeArray<float> _WireGiPool0, _WireGiPool1, _WireGiPool2, _WireGiPool3;
SamplerState sampler_point_clamp;

// which lamp's shadow cube a light standing at a point has, -1: none
float WireLampMap(float3 light)
{
    float found = -1, best = 0.25; // a flame moves its light about a little
    [loop] for (int n = 0; n < _WireGiLampCount; n++)
    {
        if (_WireGiMaps[n * 2 + 1].y < 0) continue;
        float3 off = _WireGiMaps[n * 2].xyz - light;
        if (dot(off, off) < best) { best = dot(off, off); found = n; }
    }
    return found;
}

// how much of that lamp's light gets to a point, past what stands between
float WireLampSeen(float map, float3 at)
{
    [branch] if (map < 0) return 1;
    float4 from = _WireGiMaps[(int)map * 2], cube = _WireGiMaps[(int)map * 2 + 1];
    float3 v = at - from.xyz;
    float4 c = float4(v, cube.x);
    float4 four = cube.y == 0 ? _WireGiPool0.Gather(sampler_point_clamp, c) : cube.y == 1 ? _WireGiPool1.Gather(sampler_point_clamp, c)
                : cube.y == 2 ? _WireGiPool2.Gather(sampler_point_clamp, c) : _WireGiPool3.Gather(sampler_point_clamp, c);
    return dot(step(four, 1 - length(v) * from.w), 0.25);
}
#endif
