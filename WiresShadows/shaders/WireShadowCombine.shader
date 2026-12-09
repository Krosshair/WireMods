// Full-face passes for the shadow maps: drawn with DrawProcedural, three vertices.
Shader "Hidden/WireShadowCombine"
{
    SubShader
    {
        // Pass 0: empties the moving temp inside the scissor rect (a clear
        // would wipe the whole texture).
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((id << 1) & 2, id & 2);
                return float4(p * 2 - 1, 0, 1);
            }
            float4 frag() : SV_Target { return float4(60000, 60000, 0, 0); }
            ENDCG
        }
        // Pass 1: every cached or moving face, stored in the shared distance array
        // copied into the native comparison depth.
        Pass
        {
            Name "WIRE_FACE_DEPTH"
            ZTest Always ZWrite On Cull Off ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            Texture2DArray<float> _WireFaceDistances;
            int _WireFaceSourceSlice;
            float _WireNativeInvRange;
            float4 vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((id << 1) & 2, id & 2);
                return float4(p * 2 - 1, 0, 1);
            }
            float frag(float4 pos : SV_POSITION) : SV_Depth
            {
                float d = _WireFaceDistances.Load(int4(int2(pos.xy), _WireFaceSourceSlice, 0));
                float depth01 = saturate(d * _WireNativeInvRange);
                #if defined(UNITY_REVERSED_Z)
                    return 1.0 - depth01;
                #else
                    return depth01;
                #endif
            }
            ENDCG
        }
        // Pass 2: pieces and rocks drawn by their own material's shadow pass (ShadowCache,
        // DrawRippled): their depth along the face's axis turned into a distance from the light, and
        // put into the one-render face where nearer.
        Pass
        {
            ZTest Always ZWrite Off Cull Off ColorMask R
            BlendOp Min Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            Texture2D<float> _WireRippleDepth;
            float4 _WireRippleParams; // the face projection's m23 and m22, the face size
            float _WireNearCut;
            float4 vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((id << 1) & 2, id & 2);
                return float4(p * 2 - 1, 0, 1);
            }
            float frag(float4 pos : SV_POSITION) : SV_Target
            {
                float d = _WireRippleDepth.Load(int3(pos.xy, 0));
                #if defined(UNITY_REVERSED_Z)
                    if (d <= 0) discard;
                #else
                    if (d >= 1) discard;
                #endif
                float viewZ = _WireRippleParams.x / (d + _WireRippleParams.y);
                // a 90 degree face: the pixel's place on it (-1..1) is how far its ray leans off the axis
                float2 lean = pos.xy / _WireRippleParams.z * 2 - 1;
                float dist = viewZ * sqrt(1 + dot(lean, lean));
                if (dist < _WireNearCut) discard;
                // The card gave the depth its slope bias (DrawRippledInto); the ray also grows toward the
                // face's edges (as Biased in WireShadowFrontBack), worked out here, a texel being 2 / size.
                float longer = 1.5 * viewZ * (abs(lean.x) + abs(lean.y)) / sqrt(1 + dot(lean, lean)) * 2 / _WireRippleParams.z;
                return dist + longer;
            }
            ENDCG
        }
        // Cached faces with ripple geometry: combine and publish directly.
        Pass
        {
            Name "WIRE_CACHE_FUSED_DEPTH"
            ZTest Always ZWrite On Cull Off ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            Texture2DArray<float> _WireFaceDistances;
            Texture2D<float> _WireRippleDepth;
            int _WireFaceSourceSlice;
            float _WireNativeInvRange;
            float4 _WireRippleParams;
            float _WireNearCut;
            float4 vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((id << 1) & 2, id & 2);
                return float4(p * 2 - 1, 0, 1);
            }
            float frag(float4 pos : SV_POSITION) : SV_Depth
            {
                float flat = _WireFaceDistances.Load(int4(int2(pos.xy), _WireFaceSourceSlice, 0));
                float d = _WireRippleDepth.Load(int3(pos.xy, 0));
                #if defined(UNITY_REVERSED_Z)
                    [branch] if (d > 0)
                #else
                    [branch] if (d < 1)
                #endif
                {
                    float viewZ = _WireRippleParams.x / (d + _WireRippleParams.y);
                    float2 lean = pos.xy / _WireRippleParams.z * 2 - 1;
                    float dist = viewZ * sqrt(1 + dot(lean, lean));
                    if (!(dist < _WireNearCut))
                    {
                        float longer = 1.5 * viewZ * (abs(lean.x) + abs(lean.y)) / sqrt(1 + dot(lean, lean)) * 2 / _WireRippleParams.z;
                        flat = min(flat, dist + longer);
                    }
                }
                float depth01 = saturate(flat * _WireNativeInvRange);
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
            Name "WIRE_MOVING_RIPPLE_DEPTH"
            ZTest LEqual ZWrite On Cull Off ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            Texture2D<float> _WireRippleDepth;
            float4 _WireRippleParams; // the face projection's m23 and m22, the face size
            float _WireNearCut; float _WireNativeInvRange;
            float4 vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((id << 1) & 2, id & 2);
                return float4(p * 2 - 1, 0, 1);
            }
            float frag(float4 pos : SV_POSITION) : SV_Depth
            {
                float d = _WireRippleDepth.Load(int3(pos.xy, 0));
                #if defined(UNITY_REVERSED_Z)
                    if (d <= 0) discard;
                #else
                    if (d >= 1) discard;
                #endif
                float viewZ = _WireRippleParams.x / (d + _WireRippleParams.y);
                // a 90 degree face: the pixel's place on it (-1..1) is how far its ray leans off the axis
                float2 lean = pos.xy / _WireRippleParams.z * 2 - 1;
                float dist = viewZ * sqrt(1 + dot(lean, lean));
                if (dist < _WireNearCut) discard;
                // The card gave the depth its slope bias (DrawRippledInto); the ray also grows toward the
                // face's edges (as Biased in WireShadowFrontBack), worked out here, a texel being 2 / size.
                float longer = 1.5 * viewZ * (abs(lean.x) + abs(lean.y)) / sqrt(1 + dot(lean, lean)) * 2 / _WireRippleParams.z;
                float depth01 = saturate((dist + longer) * _WireNativeInvRange);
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
            Name "WIRE_CLEAR_NATIVE_DEPTH"
            ZTest Always ZWrite On Cull Off ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            float4 vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((id << 1) & 2, id & 2);
                return float4(p * 2 - 1, 0, 1);
            }
            float frag() : SV_Depth
            {
                #if defined(UNITY_REVERSED_Z)
                    return 0;
                #else
                    return 1;
                #endif
            }
            ENDCG
        }
    }
}
