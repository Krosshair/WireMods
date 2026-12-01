// Cached shadow maps, drawn straight from each light's own casters (ShadowCache.DrawDirect and
// DrawUntaggedOnePass, no camera): the distance to the nearest surface, the geometry as it is (min
// blending, no depth buffer: a distance is its own depth). As FINAL FANTASY XVI's oriented depth
// bias has it (S. Fatnassi, 2023, section 4.2): no constant bias, a slope bias here (Biased, for the
// filter's reach) and 2 mm in the lighting (WireFiltered). Combine pass 4 copies the face into the depth map.
// Full floats: half floats step 2 mm at 2 m and 8 mm at 8 m.
Shader "Hidden/WireShadowFrontBack"
{
    CGINCLUDE
    #include "UnityCG.cginc"
    float3 _WireLightCenter;
    float _WireNearCut;
    float _WireProxy;
    sampler2D _MainTex;
    float4 _MainTex_ST;
    float _Cutoff;
    float _WireClip;
    float WireDist(float3 world)
    {
        float d = length(world);
        // 0: models, cut at the near plane. 1: colliders inside it only.
        // 2: walls, floors and roofs as their colliders, everywhere.
        if (_WireProxy < 0.5 ? d < _WireNearCut : _WireProxy < 1.5 && d > _WireNearCut)
            discard;
        return d;
    }
    struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
    struct v2f { float4 pos : SV_POSITION; float3 world : TEXCOORD0; float2 uv : TEXCOORD1; float3 normal : TEXCOORD2; float viewZ : TEXCOORD3; };
    v2f vert(appdata v)
    {
        UNITY_SETUP_INSTANCE_ID(v);
        v2f o;
        precise float3 modelToLight = unity_ObjectToWorld._m03_m13_m23 - _WireLightCenter;
        precise float3 world = mul((float3x3)unity_ObjectToWorld, v.vertex.xyz) + modelToLight;
        o.pos = mul(UNITY_MATRIX_P, float4(mul((float3x3)UNITY_MATRIX_V, world), 1.0));
        o.world = world;
        o.viewZ = abs(mul((float3x3)UNITY_MATRIX_V, world).z); // depth along the face's axis
        o.uv = TRANSFORM_TEX(v.uv, _MainTex);
        o.normal = UnityObjectToWorldNormal(v.normal);
        return o;
    }
    // Whether this surface faces the light. Told by the triangle itself (turned outward by the
    // mesh's normals), not by which way it's wound on screen: a face is drawn without a camera, and
    // a winding flipped by the render target would swap fronts and backs.
    bool FacesLight(v2f i)
    {
        float3 t = cross(ddx(i.world), ddy(i.world));
        if (dot(t, i.normal) < 0) t = -t;
        return dot(t, i.world) < 0;
    }
    void Holes(v2f i)
    {
        // holes only where a cutoff (_WireClip) says so
        if (_WireClip > 0.5 || _Cutoff > 0.001)
            clip(tex2D(_MainTex, i.uv).a - max(_Cutoff, 0.01));
    }
    // The slope bias for a map read 1.5 texels round a point (WireFiltered), stored as a distance:
    // the surface moves back by what 1 / viewZ changes over that reach (as Direct3D's slope-scaled
    // depth bias counts it, depth being linear in 1 / viewZ), plus what the ray itself grows by, since
    // a ray further from the face's axis is longer to the same depth. Asked for first, before
    // anything is discarded.
    float Biased(v2f i, float dist)
    {
        float inv = 1 / i.viewZ;
        float len = length(i.world) / i.viewZ;
        float slope = 1.5 * (abs(ddx(inv)) + abs(ddy(inv)));
        float longer = 1.5 * i.viewZ * (abs(ddx(len)) + abs(ddy(len)));
        // never past the empty map's 60000, however edge on
        return min(dist / max(1 - slope * i.viewZ, 1e-4) + longer, 60000);
    }
    float4 fragSurface(v2f i) : SV_Target
    {
        float dist = Biased(i, length(i.world));
        Holes(i);
        WireDist(i.world); // the near cut
        return dist;
    }
    float4 fragBack(v2f i) : SV_Target
    {
        float dist = Biased(i, length(i.world));
        WireDist(i.world);
        if (FacesLight(i)) discard;
        return dist;
    }
    ENDCG

    SubShader
    {
        // 0: two-sided sheets (a banner).
        Pass
        {
            Cull Off ZTest Always ZWrite Off ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSurface
            #pragma multi_compile_instancing
            ENDCG
        }
        // 1: models.
        Pass
        {
            Cull Off ZTest Always ZWrite Off ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragSurface
            #pragma multi_compile_instancing
            ENDCG
        }
        // 2: colliders: only as backs.
        Pass
        {
            Cull Off ZTest Always ZWrite Off ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragBack
            #pragma multi_compile_instancing
            ENDCG
        }
    }
}
