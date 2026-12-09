// Moving maps (characters, swinging doors, dropped items, machines, the building preview): every
// light's moving faces this frame in one draw per object (WIREGSBATCH), each texel keeping the
// nearest surface's distance from the light (min blending, no depth test).
Shader "Hidden/WireShadowDistance"
{
    CGINCLUDE
    #include "UnityCG.cginc"
    float3 _WireLightCenter;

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
        float inv = 1 / viewZ;
        float dist = length(d);
        float len = dist / viewZ;
        float slope = 1.5 * (abs(ddx(inv)) + abs(ddy(inv)));
        float longer = 1.5 * viewZ * (abs(ddx(len)) + abs(ddy(len)));
        return min(dist / max(1 - slope * viewZ, 1e-4) + longer, 60000);
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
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
            sampler2D _MainTex;
            float4 _MainTex_ST;
            float _Cutoff;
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
            sampler2D _MainTex;
            float4 _MainTex_ST;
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
        // Direct native moving depth: same caster math, no distance publication.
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
            sampler2D _MainTex;
            float4 _MainTex_ST;
            float _Cutoff;
            struct Entry { float4x4 vp; float4 center; float4 extra; }; // center.w: slot; extra.x: count index, .y: light slot
            StructuredBuffer<Entry> _WireEntries; float4 _WireMovingRects[24];
            float _WireEntryStart, _WireEntryCount;
            struct bIn { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID }; // instanced: a broken piece's chunks
            struct v2gB { float3 offset : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD4; float3 translation : TEXCOORD5; };
            struct g2fB
            {
                float4 pos : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1;
                nointerpolation float3 center : TEXCOORD2; nointerpolation float2 count : TEXCOORD3;
                float2 uv : TEXCOORD4;
                nointerpolation float invRange : TEXCOORD6; nointerpolation float4 rect : TEXCOORD7; uint slice : SV_RenderTargetArrayIndex;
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
                    o.center = en.center.xyz; o.count = en.extra.xy; o.invRange = en.extra.z; o.rect = _WireMovingRects[(uint)en.extra.w];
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
            sampler2D _MainTex;
            float4 _MainTex_ST;
            float _WireSheetCut;
            struct Entry { float4x4 vp; float4 center; float4 extra; };
            StructuredBuffer<Entry> _WireEntries; float4 _WireMovingRects[24];
            float _WireEntryStart, _WireEntryCount;
            struct sIn { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2gS { float3 offset : TEXCOORD0; float2 uv : TEXCOORD1; float alpha : TEXCOORD2; float3 translation : TEXCOORD5; };
            struct g2fS
            {
                float4 pos : SV_POSITION; float3 world : TEXCOORD0; float2 uv : TEXCOORD1; float alpha : TEXCOORD2;

                nointerpolation float invRange : TEXCOORD6; nointerpolation float4 rect : TEXCOORD7; uint slice : SV_RenderTargetArrayIndex;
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
                    o.slice = (uint)(en.center.w + 0.5); o.invRange = en.extra.z; o.rect = _WireMovingRects[(uint)en.extra.w];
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
