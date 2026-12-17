// Cached shadow maps, drawn straight from each light's own casters (ShadowCache.DrawDirect and
// DrawUntaggedOnePass, no camera): the distance to the nearest surface, the geometry as it is (min
// blending, no depth buffer: a distance is its own depth). As FINAL FANTASY XVI's oriented depth
// bias has it (S. Fatnassi, 2023, section 4.2): no constant bias, a slope bias here (Biased, for the
// filter's reach) and 2 mm in the lighting (WireFiltered). Combine pass 1 copies the face into the depth map.
// Full floats: half floats step 2 mm at 2 m and 8 mm at 8 m.
Shader "Hidden/WireShadowCaster"
{
    CGINCLUDE
    #include "UnityCG.cginc"
    #include "WireShadowMath.cginc"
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
        return WireBiasedDistance(dist, i.viewZ);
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
    // A machine's turning parts (Machines.cs): while one is drawn into a light's moving map, any
    // of its pixels the light reaches past that light's own walls (its cached map) marks
    // _WireMachineSeen[count index - 1]. A machine that never marks it over a whole turn shades
    // nothing that light shows, and that light stops drawing it. 0: not counting.
    #if SHADER_TARGET >= 45
    RWStructuredBuffer<uint> _WireMachineSeen : register(u1);
    float4 _WireShadowLights[96];
    float _WireMapTier[96];
    float _WireMapCube[96];
    float _WireNativeInvRanges[96];
    float4 _WireTierRes;
    TextureCubeArray<float> _WireTier0, _WireTier1, _WireTier2, _WireTier3;
    SamplerComparisonState sampler_linear_clamp_compare;

    float WireCountTap(int tier, float3 d, float cube, float compare)
    {
        float4 c = float4(d, cube);
        if (tier == 0) return _WireTier0.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
        if (tier == 1) return _WireTier1.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
        if (tier == 2) return _WireTier2.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
        return _WireTier3.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
    }

    // four taps with 1 cm to spare: lit by this light past its walls?
    void WireCountFor(float3 relative, float3 center, float countIndex, float countSlot)
    {
        if (countIndex < 0.5) return;
        uint idx = (uint)countIndex - 1;
        int slot = (int)countSlot;
        int tier = (int)_WireMapTier[slot];
        if (tier < 0) { _WireMachineSeen[idx] = 1; return; }
        float3 v = relative + (center - _WireShadowLights[slot].xyz);
        float r = length(v);
        float z = r / _WireTierRes[tier];
        float compare = saturate((r - 0.01) * _WireNativeInvRanges[slot]);
        #if defined(UNITY_REVERSED_Z)
            compare = 1.0 - compare;
        #endif
        float cube = _WireMapCube[slot];
        float lit = WireCountTap(tier, v + float3(z, z, z), cube, compare) + WireCountTap(tier, v + float3(-z, -z, z), cube, compare) +
                    WireCountTap(tier, v + float3(-z, z, -z), cube, compare) + WireCountTap(tier, v + float3(z, -z, -z), cube, compare);
        if (lit > 0) _WireMachineSeen[idx] = 1;
    }
    #else
    void WireCountFor(float3 relative, float3 center, float countIndex, float countSlot) { }
    #endif

    // A moving map holds the distance to the nearest surface, with the same slope bias as the cached
    // maps (Biased in WireShadowFrontBack: for a map read 1.5 texels round a point). The depth along
    // the face's axis is the largest part of the way from the light. Asked for before anything is
    // discarded.
    float WireMovingDist(float3 d)
    {

        float3 a = abs(d);
        float viewZ = max(max(a.x, a.y), a.z);
        return WireBiasedDistance(length(d), viewZ);
    }
    ENDCG

    SubShader
    {
        // 0: ordinary models and two-sided sheets.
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
        // 1: colliders: only as backs.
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
        // 2: flat models drawn from the indirect face list.
        Pass
        {
            Name "WIRE_FLAT_BATCH"
            Cull Off ZTest Always ZWrite Off ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vertBatch
            #pragma fragment fragSurface
            #include "WireBatch.cginc"

            v2f vertBatch(float4 vertex : POSITION, float2 uv : TEXCOORD0, uint instance : SV_InstanceID)
            {
                WirePieceInst p = _WireInst[WirePiece(instance)];
                float3x3 model = transpose(float3x3(p.o2w[0].xyz, p.o2w[1].xyz, p.o2w[2].xyz));
                precise float3 modelToLight = p.o2w[3].xyz - _WireLightCenter;
                precise float3 world = mul(model, vertex.xyz) + modelToLight;
                float3 face = mul((float3x3)UNITY_MATRIX_V, world);
                v2f o;
                o.pos = mul(UNITY_MATRIX_P, float4(face, 1));
                o.world = world;
                o.viewZ = abs(face.z);
                o.uv = TRANSFORM_TEX(uv, _MainTex);
                o.normal = 0;
                return o;
            }
            ENDCG
        }
        // Moving shadows of every light this frame in one draw per object (ShadowCache, the batch):
        // each entry is one light's cube face (its light-relative view-projection, the light's centre, the scratch
        // slot it goes to, and the machine count for it); the geometry shader copies each triangle
        // to every entry the object has, up to 6 a draw (a small geometry shader output runs far faster).
        Pass
        {
            Name "WIREGSBATCH"
            Cull Off ZWrite Off ZTest Always
            BlendOp Min
            Blend One One
            CGPROGRAM
            #pragma vertex vertB
            #pragma geometry geomB
            #pragma fragment fragB
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ WIRE_CUT
            #pragma target 5.0
            #pragma require geometry
            struct Entry { float4x4 vp; float4 center; float4 extra; }; // center.w: slot; extra.x: count index, .y: light slot
            StructuredBuffer<Entry> _WireEntries;
            float _WireEntryStart, _WireEntryCount;
            struct bIn { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID }; // instanced: a broken piece's chunks
            struct v2gB { float3 offset : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD4; float3 translation : TEXCOORD5; };
            struct g2fB
            {
                float4 pos : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1;
                nointerpolation float3 center : TEXCOORD2; nointerpolation float2 count : TEXCOORD3;
                float2 uv : TEXCOORD4;
                uint slice : SV_RenderTargetArrayIndex;
            };
            v2gB vertB(bIn v)
            {
                v2gB o;
                UNITY_SETUP_INSTANCE_ID(v);
                o.offset = mul((float3x3)unity_ObjectToWorld, v.vertex.xyz); o.translation = unity_ObjectToWorld._m03_m13_m23;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }
            [maxvertexcount(18)]
            void geomB(triangle v2gB p[3], inout TriangleStream<g2fB> stream)
            {
                uint start = (uint)(_WireEntryStart + 0.5), count = min((uint)(_WireEntryCount + 0.5), 6u);
                for (uint e = 0; e < count; e++)
                {
                    Entry en = _WireEntries[start + e];
                    precise float3 modelToLight = p[0].translation - en.center.xyz;
                    precise float3 r0 = p[0].offset + modelToLight;
                    precise float3 r1 = p[1].offset + modelToLight;
                    precise float3 r2 = p[2].offset + modelToLight;
                    float4 c0 = mul(en.vp, float4(r0, 1));
                    float4 c1 = mul(en.vp, float4(r1, 1));
                    float4 c2 = mul(en.vp, float4(r2, 1));
                    if ((c0.x > c0.w && c1.x > c1.w && c2.x > c2.w) || (c0.x < -c0.w && c1.x < -c1.w && c2.x < -c2.w) ||
                        (c0.y > c0.w && c1.y > c1.w && c2.y > c2.w) || (c0.y < -c0.w && c1.y < -c1.w && c2.y < -c2.w))
                        continue;
                    g2fB o;
                    o.slice = (uint)(en.center.w + 0.5);
                    o.center = en.center.xyz; o.count = en.extra.xy;
                    o.pos = c0; o.world = r0; o.normal = p[0].normal; o.uv = p[0].uv; stream.Append(o);
                    o.pos = c1; o.world = r1; o.normal = p[1].normal; o.uv = p[1].uv; stream.Append(o);
                    o.pos = c2; o.world = r2; o.normal = p[2].normal; o.uv = p[2].uv; stream.Append(o);
                    stream.RestartStrip();
                }
            }
            float4 fragB(g2fB i) : SV_Target
            {
                float dist = WireMovingDist(i.world);
                #ifdef WIRE_CUT
                clip(tex2D(_MainTex, i.uv).a - max(_Cutoff, 0.01));
                #endif
                WireCountFor(i.world, i.center, i.count.x, i.count.y);
                return float4(dist, 0, 0, 0);
            }
            ENDCG
        }
        // Particles (a broken piece's dust and rocks, sawdust, a fire's sparks), in the same batch as
        // WIREGSBATCH: each particle system drawn once for up to 6 light faces, not once per face.
        // Cut out by their texture's alpha times their own fade (vertex colour), at the material's
        // cutoff (0 for a solid one: whole).
        Pass
        {
            Name "WIRESHEETBATCH"
            Cull Off ZWrite Off ZTest Always
            BlendOp Min
            Blend One One
            CGPROGRAM
            #pragma vertex vertS
            #pragma geometry geomS
            #pragma fragment fragS
            #pragma target 5.0
            #pragma require geometry
            float _WireSheetCut;
            struct Entry { float4x4 vp; float4 center; float4 extra; };
            StructuredBuffer<Entry> _WireEntries;
            float _WireEntryStart, _WireEntryCount;
            struct sIn { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2gS { float3 offset : TEXCOORD0; float2 uv : TEXCOORD1; float alpha : TEXCOORD2; float3 translation : TEXCOORD5; };
            struct g2fS
            {
                float4 pos : SV_POSITION; float3 world : TEXCOORD0; float2 uv : TEXCOORD1; float alpha : TEXCOORD2;

                uint slice : SV_RenderTargetArrayIndex;
            };
            v2gS vertS(sIn v)
            {
                v2gS o;
                o.offset = mul((float3x3)unity_ObjectToWorld, v.vertex.xyz); o.translation = unity_ObjectToWorld._m03_m13_m23;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.alpha = v.color.a;
                return o;
            }
            [maxvertexcount(18)]
            void geomS(triangle v2gS p[3], inout TriangleStream<g2fS> stream)
            {
                uint start = (uint)(_WireEntryStart + 0.5), count = min((uint)(_WireEntryCount + 0.5), 6u);
                for (uint e = 0; e < count; e++)
                {
                    Entry en = _WireEntries[start + e];
                    precise float3 modelToLight = p[0].translation - en.center.xyz;
                    precise float3 r0 = p[0].offset + modelToLight;
                    precise float3 r1 = p[1].offset + modelToLight;
                    precise float3 r2 = p[2].offset + modelToLight;
                    float4 c0 = mul(en.vp, float4(r0, 1));
                    float4 c1 = mul(en.vp, float4(r1, 1));
                    float4 c2 = mul(en.vp, float4(r2, 1));
                    if ((c0.x > c0.w && c1.x > c1.w && c2.x > c2.w) || (c0.x < -c0.w && c1.x < -c1.w && c2.x < -c2.w) ||
                        (c0.y > c0.w && c1.y > c1.w && c2.y > c2.w) || (c0.y < -c0.w && c1.y < -c1.w && c2.y < -c2.w))
                        continue;
                    g2fS o;
                    o.slice = (uint)(en.center.w + 0.5);
                    o.pos = c0; o.world = r0; o.uv = p[0].uv; o.alpha = p[0].alpha; stream.Append(o);
                    o.pos = c1; o.world = r1; o.uv = p[1].uv; o.alpha = p[1].alpha; stream.Append(o);
                    o.pos = c2; o.world = r2; o.uv = p[2].uv; o.alpha = p[2].alpha; stream.Append(o);
                    stream.RestartStrip();
                }
            }
            float4 fragS(g2fS i) : SV_Target
            {
                float dist = WireMovingDist(i.world);
                clip(tex2D(_MainTex, i.uv).a * i.alpha - _WireSheetCut);
                return float4(dist, 0, 0, 0);
            }
            ENDCG
        }
        // 0: ordinary models and two-sided sheets.
        Pass
        {
            Name "WIRE_CACHE_DEPTH_SURFACE"
            Cull Off ZTest LEqual ZWrite On ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
    // Conservative depth rejection for the cached flat faces. The RFloat
    // minimum remains the published answer; depth only rejects fragments
    // that cannot beat it. All fragments at a pixel use the same monotonic
    // conversion, and equal depth values still pass the test.

    float4 _WireCacheDepthParams; // projection m23, m22, inverse face size, inverse focal length
    struct CacheInput
    {
        linear noperspective centroid float4 pos : SV_POSITION;
        float3 world : TEXCOORD0;
        float2 uv : TEXCOORD1;
        float3 normal : TEXCOORD2;
        float viewZ : TEXCOORD3;
    };
    struct CacheOutput { float4 color : SV_Target; float depth : SV_DepthLessEqual; };
    v2f CacheSurface(CacheInput i)
    {
        v2f s;
        s.pos=i.pos;s.world=i.world;s.uv=i.uv;s.normal=i.normal;s.viewZ=i.viewZ;
        return s;
    }
    float CacheRejectDepth(float2 pixel,float d)
    {
        float2 lean=(pixel*_WireCacheDepthParams.z*2-1)*_WireCacheDepthParams.w;
        float ray=sqrt(1+dot(lean,lean));
        // A conservative rounding allowance only reduces rejection; it
        // does not modify the distance written to the color target.
        return saturate(_WireCacheDepthParams.x*(ray/d)-_WireCacheDepthParams.y-0.00002);
    }
    CacheOutput fragSurfaceDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragSurface(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }
    CacheOutput fragBackDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragBack(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }


            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma vertex vert
            #pragma fragment fragSurfaceDepth
            #pragma multi_compile_instancing
            ENDCG
        }
        // 1: colliders: only as backs.
        Pass
        {
            Name "WIRE_CACHE_DEPTH_BACK"
            Cull Off ZTest LEqual ZWrite On ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
    // Conservative depth rejection for the cached flat faces. The RFloat
    // minimum remains the published answer; depth only rejects fragments
    // that cannot beat it. All fragments at a pixel use the same monotonic
    // conversion, and equal depth values still pass the test.

    float4 _WireCacheDepthParams; // projection m23, m22, inverse face size, inverse focal length
    struct CacheInput
    {
        linear noperspective centroid float4 pos : SV_POSITION;
        float3 world : TEXCOORD0;
        float2 uv : TEXCOORD1;
        float3 normal : TEXCOORD2;
        float viewZ : TEXCOORD3;
    };
    struct CacheOutput { float4 color : SV_Target; float depth : SV_DepthLessEqual; };
    v2f CacheSurface(CacheInput i)
    {
        v2f s;
        s.pos=i.pos;s.world=i.world;s.uv=i.uv;s.normal=i.normal;s.viewZ=i.viewZ;
        return s;
    }
    float CacheRejectDepth(float2 pixel,float d)
    {
        float2 lean=(pixel*_WireCacheDepthParams.z*2-1)*_WireCacheDepthParams.w;
        float ray=sqrt(1+dot(lean,lean));
        // A conservative rounding allowance only reduces rejection; it
        // does not modify the distance written to the color target.
        return saturate(_WireCacheDepthParams.x*(ray/d)-_WireCacheDepthParams.y-0.00002);
    }
    CacheOutput fragSurfaceDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragSurface(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }
    CacheOutput fragBackDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragBack(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }


            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma vertex vert
            #pragma fragment fragBackDepth
            #pragma multi_compile_instancing
            ENDCG
        }
        // 2: flat models drawn from the indirect face list.
        Pass
        {
            Name "WIRE_CACHE_DEPTH_FLAT"
            Cull Off ZTest LEqual ZWrite On ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
    // Conservative depth rejection for the cached flat faces. The RFloat
    // minimum remains the published answer; depth only rejects fragments
    // that cannot beat it. All fragments at a pixel use the same monotonic
    // conversion, and equal depth values still pass the test.

    float4 _WireCacheDepthParams; // projection m23, m22, inverse face size, inverse focal length
    struct CacheInput
    {
        linear noperspective centroid float4 pos : SV_POSITION;
        float3 world : TEXCOORD0;
        float2 uv : TEXCOORD1;
        float3 normal : TEXCOORD2;
        float viewZ : TEXCOORD3;
    };
    struct CacheOutput { float4 color : SV_Target; float depth : SV_DepthLessEqual; };
    v2f CacheSurface(CacheInput i)
    {
        v2f s;
        s.pos=i.pos;s.world=i.world;s.uv=i.uv;s.normal=i.normal;s.viewZ=i.viewZ;
        return s;
    }
    float CacheRejectDepth(float2 pixel,float d)
    {
        float2 lean=(pixel*_WireCacheDepthParams.z*2-1)*_WireCacheDepthParams.w;
        float ray=sqrt(1+dot(lean,lean));
        // A conservative rounding allowance only reduces rejection; it
        // does not modify the distance written to the color target.
        return saturate(_WireCacheDepthParams.x*(ray/d)-_WireCacheDepthParams.y-0.00002);
    }
    CacheOutput fragSurfaceDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragSurface(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }
    CacheOutput fragBackDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragBack(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }


            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma vertex vertBatch
            #pragma fragment fragSurfaceDepth
            #include "WireBatch.cginc"

            v2f vertBatch(float4 vertex : POSITION, float2 uv : TEXCOORD0, uint instance : SV_InstanceID)
            {
                WirePieceInst p = _WireInst[WirePiece(instance)];
                float3x3 model = transpose(float3x3(p.o2w[0].xyz, p.o2w[1].xyz, p.o2w[2].xyz));
                precise float3 modelToLight = p.o2w[3].xyz - _WireLightCenter;
                precise float3 world = mul(model, vertex.xyz) + modelToLight;
                float3 face = mul((float3x3)UNITY_MATRIX_V, world);
                v2f o;
                o.pos = mul(UNITY_MATRIX_P, float4(face, 1));
                o.world = world;
                o.viewZ = abs(face.z);
                o.uv = TRANSFORM_TEX(uv, _MainTex);
                o.normal = 0;
                return o;
            }
            ENDCG
        }
        // Every batched piece of one shared model and one texture in one draw: the card wrote which clusters to
        // draw (WirePieceCull, FaceExpand), and each vertex is read from the shared model itself.
        // The same output as WIRE_CACHE_DEPTH_FLAT, holes included.
        Pass
        {
            Name "WIRE_CACHE_DEPTH_POOL"
            Cull Off ZTest LEqual ZWrite On ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
    // Conservative depth rejection for the cached flat faces. The RFloat
    // minimum remains the published answer; depth only rejects fragments
    // that cannot beat it. All fragments at a pixel use the same monotonic
    // conversion, and equal depth values still pass the test.

    float4 _WireCacheDepthParams; // projection m23, m22, inverse face size, inverse focal length
    struct CacheInput
    {
        linear noperspective centroid float4 pos : SV_POSITION;
        float3 world : TEXCOORD0;
        float2 uv : TEXCOORD1;
        float3 normal : TEXCOORD2;
        float viewZ : TEXCOORD3;
    };
    struct CacheOutput { float4 color : SV_Target; float depth : SV_DepthLessEqual; };
    v2f CacheSurface(CacheInput i)
    {
        v2f s;
        s.pos=i.pos;s.world=i.world;s.uv=i.uv;s.normal=i.normal;s.viewZ=i.viewZ;
        return s;
    }
    float CacheRejectDepth(float2 pixel,float d)
    {
        float2 lean=(pixel*_WireCacheDepthParams.z*2-1)*_WireCacheDepthParams.w;
        float ray=sqrt(1+dot(lean,lean));
        // A conservative rounding allowance only reduces rejection; it
        // does not modify the distance written to the color target.
        return saturate(_WireCacheDepthParams.x*(ray/d)-_WireCacheDepthParams.y-0.00002);
    }
    CacheOutput fragSurfaceDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragSurface(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }
    CacheOutput fragBackDepth(CacheInput i)
    {
        CacheOutput o;
        o.color=fragBack(CacheSurface(i));
        o.depth=CacheRejectDepth(i.pos.xy,o.color.x);
        return o;
    }


            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma vertex vertPool
            #pragma fragment fragSurfaceDepth
            #include "WireBatch.cginc"

            ByteAddressBuffer _WirePoolVB, _WirePoolIB;
            StructuredBuffer<uint4> _WireClusters;
            uint _WirePoolStride, _WirePoolPos, _WirePoolShort, _WirePoolFirstCluster;
            uint _WirePoolUv, _WirePoolUvHalf; // where the texture coordinates sit, for holes

            v2f vertPool(uint vertex : SV_VertexID, uint cluster : SV_InstanceID)
            {
                uint4 c = _WireClusters[_WirePoolFirstCluster + cluster];
                v2f o = (v2f)0;
                if (vertex >= c.y) return o; // past this cluster's triangles: all at one point, nothing drawn
                uint n = c.x + vertex, index;
                if (_WirePoolShort != 0)
                {
                    uint word = _WirePoolIB.Load((n * 2) & ~3u);
                    index = (n & 1) != 0 ? word >> 16 : word & 0xffff;
                }
                else index = _WirePoolIB.Load(n * 4);
                uint from = (index + c.z) * _WirePoolStride;
                float3 at = asfloat(_WirePoolVB.Load3(from + _WirePoolPos));
                float2 uv;
                if (_WirePoolUvHalf != 0)
                {
                    uint half2 = _WirePoolVB.Load(from + _WirePoolUv);
                    uv = float2(f16tof32(half2), f16tof32(half2 >> 16));
                }
                else uv = asfloat(_WirePoolVB.Load2(from + _WirePoolUv));
                WirePieceInst p = _WireInst[c.w];
                float3x3 model = transpose(float3x3(p.o2w[0].xyz, p.o2w[1].xyz, p.o2w[2].xyz));
                precise float3 modelToLight = p.o2w[3].xyz - _WireLightCenter;
                precise float3 world = mul(model, at) + modelToLight;
                float3 face = mul((float3x3)UNITY_MATRIX_V, world);
                o.pos = mul(UNITY_MATRIX_P, float4(face, 1));
                o.world = world;
                o.viewZ = abs(face.z);
                o.uv = TRANSFORM_TEX(uv, _MainTex);
                return o;
            }
            ENDCG
        }
        // Moving shadows written straight into the native depth map, in place of the batch passes and the
        // copy after them (ShadowCache, TryDirectMovingBatch). The same casters and distances: the depth
        // test keeps the nearest, as min blending did, and nothing is written outside the face's rect.
        Pass
        {
            Name "WIREGSDEPTH"
            Cull Off ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex vertB
            #pragma geometry geomB
            #pragma fragment fragB
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ WIRE_CUT
            #pragma target 5.0
            #pragma require geometry
            struct Entry { float4x4 vp; float4 center; float4 extra; }; // center.w: slot; extra.x: count index, .y: light slot
            StructuredBuffer<Entry> _WireEntries;
            float _WireEntryStart, _WireEntryCount;
            float4 _WireMovingRects[24];
            struct bIn { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID }; // instanced: a broken piece's chunks
            struct v2gB { float3 offset : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD4; float3 translation : TEXCOORD5; };
            struct g2fB
            {
                float4 pos : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1;
                nointerpolation float3 center : TEXCOORD2; nointerpolation float2 count : TEXCOORD3;
                float2 uv : TEXCOORD4;
                nointerpolation float invRange : TEXCOORD6; nointerpolation float4 rect : TEXCOORD7;
                uint slice : SV_RenderTargetArrayIndex;
            };
            v2gB vertB(bIn v)
            {
                v2gB o;
                UNITY_SETUP_INSTANCE_ID(v);
                o.offset = mul((float3x3)unity_ObjectToWorld, v.vertex.xyz); o.translation = unity_ObjectToWorld._m03_m13_m23;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }
            [maxvertexcount(18)]
            void geomB(triangle v2gB p[3], inout TriangleStream<g2fB> stream)
            {
                uint start = (uint)(_WireEntryStart + 0.5), count = min((uint)(_WireEntryCount + 0.5), 6u);
                for (uint e = 0; e < count; e++)
                {
                    Entry en = _WireEntries[start + e];
                    precise float3 modelToLight = p[0].translation - en.center.xyz;
                    precise float3 r0 = p[0].offset + modelToLight;
                    precise float3 r1 = p[1].offset + modelToLight;
                    precise float3 r2 = p[2].offset + modelToLight;
                    float4 c0 = mul(en.vp, float4(r0, 1));
                    float4 c1 = mul(en.vp, float4(r1, 1));
                    float4 c2 = mul(en.vp, float4(r2, 1));
                    if ((c0.x > c0.w && c1.x > c1.w && c2.x > c2.w) || (c0.x < -c0.w && c1.x < -c1.w && c2.x < -c2.w) ||
                        (c0.y > c0.w && c1.y > c1.w && c2.y > c2.w) || (c0.y < -c0.w && c1.y < -c1.w && c2.y < -c2.w))
                        continue;
                    g2fB o;
                    o.slice = (uint)(en.center.w + 0.5);
                    o.invRange = en.extra.z; o.rect = _WireMovingRects[(uint)en.extra.w];
                    o.center = en.center.xyz; o.count = en.extra.xy;
                    o.pos = c0; o.world = r0; o.normal = p[0].normal; o.uv = p[0].uv; stream.Append(o);
                    o.pos = c1; o.world = r1; o.normal = p[1].normal; o.uv = p[1].uv; stream.Append(o);
                    o.pos = c2; o.world = r2; o.normal = p[2].normal; o.uv = p[2].uv; stream.Append(o);
                    stream.RestartStrip();
                }
            }
            float fragB(g2fB i) : SV_Depth
            {
                float dist = WireMovingDist(i.world);
                #ifdef WIRE_CUT
                clip(tex2D(_MainTex, i.uv).a - max(_Cutoff, 0.01));
                #endif
                WireCountFor(i.world, i.center, i.count.x, i.count.y);
                if (any(i.pos.xy < i.rect.xy) || any(i.pos.xy >= i.rect.zw)) discard;
                float depth01 = saturate(dist * i.invRange);
                #if defined(UNITY_REVERSED_Z)
                    return 1.0 - depth01;
                #else
                    return depth01;
                #endif
            }
            ENDCG
        }
        Pass
        {
            Name "WIRESHEETDEPTH"
            Cull Off ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex vertS
            #pragma geometry geomS
            #pragma fragment fragS
            #pragma target 5.0
            #pragma require geometry
            float _WireSheetCut;
            struct Entry { float4x4 vp; float4 center; float4 extra; };
            StructuredBuffer<Entry> _WireEntries;
            float _WireEntryStart, _WireEntryCount;
            float4 _WireMovingRects[24];
            struct sIn { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2gS { float3 offset : TEXCOORD0; float2 uv : TEXCOORD1; float alpha : TEXCOORD2; float3 translation : TEXCOORD5; };
            struct g2fS
            {
                float4 pos : SV_POSITION; float3 world : TEXCOORD0; float2 uv : TEXCOORD1; float alpha : TEXCOORD2;

                nointerpolation float invRange : TEXCOORD6; nointerpolation float4 rect : TEXCOORD7;
                uint slice : SV_RenderTargetArrayIndex;
            };
            v2gS vertS(sIn v)
            {
                v2gS o;
                o.offset = mul((float3x3)unity_ObjectToWorld, v.vertex.xyz); o.translation = unity_ObjectToWorld._m03_m13_m23;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.alpha = v.color.a;
                return o;
            }
            [maxvertexcount(18)]
            void geomS(triangle v2gS p[3], inout TriangleStream<g2fS> stream)
            {
                uint start = (uint)(_WireEntryStart + 0.5), count = min((uint)(_WireEntryCount + 0.5), 6u);
                for (uint e = 0; e < count; e++)
                {
                    Entry en = _WireEntries[start + e];
                    precise float3 modelToLight = p[0].translation - en.center.xyz;
                    precise float3 r0 = p[0].offset + modelToLight;
                    precise float3 r1 = p[1].offset + modelToLight;
                    precise float3 r2 = p[2].offset + modelToLight;
                    float4 c0 = mul(en.vp, float4(r0, 1));
                    float4 c1 = mul(en.vp, float4(r1, 1));
                    float4 c2 = mul(en.vp, float4(r2, 1));
                    if ((c0.x > c0.w && c1.x > c1.w && c2.x > c2.w) || (c0.x < -c0.w && c1.x < -c1.w && c2.x < -c2.w) ||
                        (c0.y > c0.w && c1.y > c1.w && c2.y > c2.w) || (c0.y < -c0.w && c1.y < -c1.w && c2.y < -c2.w))
                        continue;
                    g2fS o;
                    o.slice = (uint)(en.center.w + 0.5);
                    o.invRange = en.extra.z; o.rect = _WireMovingRects[(uint)en.extra.w];
                    o.pos = c0; o.world = r0; o.uv = p[0].uv; o.alpha = p[0].alpha; stream.Append(o);
                    o.pos = c1; o.world = r1; o.uv = p[1].uv; o.alpha = p[1].alpha; stream.Append(o);
                    o.pos = c2; o.world = r2; o.uv = p[2].uv; o.alpha = p[2].alpha; stream.Append(o);
                    stream.RestartStrip();
                }
            }
            float fragS(g2fS i) : SV_Depth
            {
                float dist = WireMovingDist(i.world);
                clip(tex2D(_MainTex, i.uv).a * i.alpha - _WireSheetCut);
                if (any(i.pos.xy < i.rect.xy) || any(i.pos.xy >= i.rect.zw)) discard;
                float depth01 = saturate(dist * i.invRange);
                #if defined(UNITY_REVERSED_Z)
                    return 1.0 - depth01;
                #else
                    return depth01;
                #endif
            }
            ENDCG
        }
    }
}
