// The sun's shadow at a point in the air, from its own cascades (GiParticles keeps the map), for the
// particle shaders that take it per pixel.
#ifndef WIRE_SUN_SHADOW_INCLUDED
#define WIRE_SUN_SHADOW_INCLUDED
UNITY_DECLARE_SHADOWMAP(_WireSunMap);
float _WireSunMapped; // 1 once the map has been kept

float WireSunShadow(float3 at)
{
    if (_WireSunMapped < 0.5) return 1;
    float3 a = at - unity_ShadowSplitSpheres[0].xyz, b = at - unity_ShadowSplitSpheres[1].xyz,
           c = at - unity_ShadowSplitSpheres[2].xyz, d = at - unity_ShadowSplitSpheres[3].xyz;
    float4 in4 = float4(dot(a, a), dot(b, b), dot(c, c), dot(d, d)) < unity_ShadowSplitSqRadii;
    in4.yzw = saturate(in4.yzw - in4.xyz);
    float4 p = float4(at, 1);
    float3 coord = mul(unity_WorldToShadow[0], p).xyz * in4.x + mul(unity_WorldToShadow[1], p).xyz * in4.y
                 + mul(unity_WorldToShadow[2], p).xyz * in4.z + mul(unity_WorldToShadow[3], p).xyz * in4.w;
    coord.z += 1 - dot(in4, 1);
    float open = UNITY_SAMPLE_SHADOW(_WireSunMap, coord);
    float eye = dot(_WorldSpaceCameraPos - at, UNITY_MATRIX_V[2].xyz);
    float far = lerp(eye, distance(at, unity_ShadowFadeCenterAndType.xyz), unity_ShadowFadeCenterAndType.w);
    open = min(open + saturate(far * _LightShadowData.z + _LightShadowData.w), 1);
    return open * (1 - _LightShadowData.x) + _LightShadowData.x;
}
#endif
