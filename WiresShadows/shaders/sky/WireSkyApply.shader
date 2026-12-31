// Swaps Valheim's one ambient colour in the light buffer for what really arrives at each surface.
// Unity's deferred surfaces put ambient x diffuse colour x occlusion there as they are drawn; the
// baked textures say what the light there is, and the difference is taken out or added. Blended
// straight into the buffer (a signed float target, as Valheim's HDR one is): add the difference,
// then lift anything below nothing back to it.
Shader "Hidden/WireSkyApply"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always ColorMask RGB
        Blend One One

        CGINCLUDE
        #include "UnityCG.cginc"
        #define WIRE_GI_WALLS
        #include "WireGi.cginc"
        Texture2D _CameraGBufferTexture0;
        Texture2D<float> _WireSkyDepth;
        Texture2D<float4> _WireSkyNormal;
        float4x4 _InvViewProj;
        float4x4 _InvViewProjNear; // the same, measured from the eye: far from the world's middle the other rounds coarsely
        float4 _Screen;          // pixels
        float4 _Ambient;
        float _WireMultiBounce;  // Multi-bounce AO is on
        // how far the sky's shine comes through at each pixel: worked out with the light, off the same probes
        // and wall checks, and put on the reflections by the last pass
        RWTexture2D<float> _WireSkyShineOut : register(u1);
        Texture2D<float> _WireSkyShine;

        float4 vert(uint id : SV_VertexID) : SV_Position
        {
            return float4((id << 1 & 2) * 2.0 - 1.0, (id & 2) * 2.0 - 1.0, 0, 1);
        }
        // the look of the light that arrives, less Valheim's ambient, on the surface at this pixel
        // Light bounces around inside a corner, so a bright surface is darkened less by the occlusion v
        // and a coloured one keeps its hue: GTAO multi-bounce, as in WireAOApply.shader.
        float3 Bounced(float v, float3 albedo)
        {
            float3 a = 2.0404 * albedo - 0.3324, b = -4.7951 * albedo + 0.6417, c = 2.7552 * albedo + 0.6903;
            return _WireMultiBounce > 0.5 ? max(v, ((v * a + b) * v + c) * v) : v;
        }

        float3 FromEye(int2 p)
        {
            float4 w = mul(_InvViewProjNear, float4((p + 0.5) / _Screen.xy * 2 - 1, _WireSkyDepth.Load(int3(p, 0)), 1));
            return w.xyz / w.w;
        }

        // The way off the surface as it is built, from the depth beside it (on each axis the neighbour on
        // the same face). The stored normal carries the normal map's tilt, and stepping off along that
        // walks the lookup up into a ledge or a tread, where only dark probes are.
        float3 Built(int2 p)
        {
            float3 at = FromEye(p);
            float3 side[2];
            for (int i = 0; i < 2; i++)
            {
                int2 step = i == 0 ? int2(1, 0) : int2(0, 1);
                float3 a = FromEye(p + step) - at;
                float3 b = at - FromEye(p - step);
                side[i] = dot(a, a) < dot(b, b) ? a : b;
            }
            float3 n = normalize(cross(side[0], side[1]));
            return dot(n, at) > 0 ? -n : n;
        }

        float3 Change(float4 at)
        {
            int3 p = int3(at.xy, 0);
            float d = _WireSkyDepth.Load(p);
            if (d <= 0) { _WireSkyShineOut[p.xy] = 1; return 0; }
            float4 world = mul(_InvViewProj, float4(at.xy / _Screen.xy * 2 - 1, d, 1));
            float3 surfaceAt = world.xyz / world.w;
            float3 off = Built(p.xy);
            // Pieces and rocks say so in the buffer's two spare bits (WirePiece, WireRock, WireRug): they are lit
            // by the shape they're built in. By the bump map, each texture pixel came out its own brightness.
            float4 stored = _WireSkyNormal.Load(p);
            float3 n = abs(stored.a - 2.0 / 3) < 0.1 ? off : normalize(stored.xyz * 2 - 1);
            float3 m = reflect(normalize(surfaceAt - _WorldSpaceCameraPos), n);
            float3 light, mirrored;
            float share = WireGiArrives(surfaceAt, off, n, m, light, mirrored);
            const float3 grey = float3(0.2126, 0.7152, 0.0722);
            // under an open sky all the shine, in a shut room next to none
            float shine = saturate(dot(mirrored, grey) / max(dot(_Ambient.rgb, grey), 1e-4));
            _WireSkyShineOut[p.xy] = share > 0 ? lerp(1, shine, share * _WireGiCentre.w) : 1;
            light = lerp(_WireGiSky.rgb, share > 0 ? light : 0, share);
            float4 surface = _CameraGBufferTexture0.Load(p);
            float3 ambient = surface.rgb * surface.a * _Ambient.rgb;
            // tinted (WireGi.cginc) but the surface as bright as before: weighed after its own colour, or brown
            // wood lit by a fire loses a third of it when that light turns blue-grey
            float3 kept = max(0, surface.rgb * Bounced(surface.a, surface.rgb));
            float3 shown = kept * WireGiTinted(light);
            shown *= dot(kept * max(0, light), grey) / max(dot(shown, grey), 1e-7);
            return (shown - ambient) * _WireGiCentre.w;
        }
        ENDCG

        Pass
        {
            BlendOp Add
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            float4 frag(float4 at : SV_Position) : SV_Target { return float4(Change(at), 0); }
            ENDCG
        }
        Pass
        {
            BlendOp Max
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            float4 frag(float4 at : SV_Position) : SV_Target { return 0; }
            ENDCG
        }
        // Into the reflections buffer, before it joins the picture: the sky's shine only as far as light really comes
        // from where the surface mirrors. Under an open sky that's all of it, in a shut room next to none.
        Pass
        {
            Blend DstColor Zero
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            float4 frag(float4 at : SV_Position) : SV_Target { return _WireSkyShine.Load(int3(at.xy, 0)).xxxx; }
            ENDCG
        }
    }
}
