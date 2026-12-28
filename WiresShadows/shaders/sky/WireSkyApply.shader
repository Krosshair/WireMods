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
        #include "WireGi.cginc"
        Texture2D _CameraGBufferTexture0;
        Texture2D<float> _WireSkyDepth;
        Texture2D<float4> _WireSkyNormal;
        float4x4 _InvViewProj;
        float4 _Screen;          // pixels
        float4 _Ambient;
        float _WireMultiBounce;  // Multi-bounce AO is on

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

        float3 Change(float4 at)
        {
            int3 p = int3(at.xy, 0);
            float d = _WireSkyDepth.Load(p);
            if (d <= 0) return 0;
            float4 world = mul(_InvViewProj, float4(at.xy / _Screen.xy * 2 - 1, d, 1));
            float3 surfaceAt = world.xyz / world.w;
            float3 n = normalize(_WireSkyNormal.Load(p).xyz * 2 - 1);
            float3 light;
            float share = WireGiArrives(surfaceAt, n, n, light);
            light = lerp(_WireGiSky.rgb, share > 0 ? light : 0, share);
            const float3 grey = float3(0.2126, 0.7152, 0.0722);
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

            float4 frag(float4 at : SV_Position) : SV_Target
            {
                int3 p = int3(at.xy, 0);
                float d = _WireSkyDepth.Load(p);
                if (d <= 0) return 1;
                float4 world = mul(_InvViewProj, float4(at.xy / _Screen.xy * 2 - 1, d, 1));
                float3 surfaceAt = world.xyz / world.w;
                float3 n = normalize(_WireSkyNormal.Load(p).xyz * 2 - 1);
                float3 m = reflect(normalize(surfaceAt - _WorldSpaceCameraPos), n);
                float3 light;
                float share = WireGiArrives(surfaceAt, n, m, light);
                if (share <= 0) return 1;
                const float3 grey = float3(0.2126, 0.7152, 0.0722);
                float seen = saturate(dot(light, grey) / max(dot(_Ambient.rgb, grey), 1e-4));
                return lerp(1, seen, share * _WireGiCentre.w);
            }
            ENDCG
        }
    }
}
