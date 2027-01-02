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
            return float4((id << 1 & 2) * 2.0 - 1.0, (id & 2) * 2.0 - 1.0, 0.5, 1);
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

        // The probes' light at every third pixel each way (their three colours before a face is turned to
        // them), and the face it was read for (w: how much of it the rings cover, below 0 for open sky).
        Texture2D<float4> _WireGiHalfR, _WireGiHalfG, _WireGiHalfB, _WireGiHalfN;
        float3 Place(int2 p, float d)
        {
            float4 w = mul(_InvViewProj, float4((p + 0.5) / _Screen.xy * 2 - 1, d, 1));
            return w.xyz / w.w;
        }

        float3 Change(float4 at, bool here_)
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
            float share = 0;
            if (here_) share = WireGiArrives(surfaceAt, off, n, m, light, mirrored);
            else
            {
            // from the half-size picture: the samples round this pixel that are on its face
            WireGiSum near = (WireGiSum)0;
            int2 h = p.xy / 3;
            float2 f = (p.xy - h * 3) / 3.0;
            float3 here = FromEye(p.xy);
            [unroll] for (int i = 0; i < 4; i++)
            {
                int2 o = int2(i & 1, i >> 1);
                int3 q = int3(h + o, 0);
                float2 part = o ? f : 1 - f;
                float weight = part.x * part.y;
                if (weight <= 0) continue; // (a pixel on the samples' own lines needs fewer of them)
                float4 face = _WireGiHalfN.Load(q);
                if (face.w < 0 || dot(face.xyz, off) <= 0.9) continue;
                // (on the same flat: within 3 cm of it, so a plank's face doesn't lend to the one behind, and no
                // further along it than a cell of the finest probes, past which the light may be another)
                float3 apart = FromEye(min(q.xy * 3, (int2)_Screen.xy - 1)) - here;
                if (abs(dot(apart, off)) >= _WireGiRings[0].w / 32 || dot(apart, apart) >= _WireGiRings[0].w * _WireGiRings[0].w / 16) continue;
                near.r += _WireGiHalfR.Load(q) * weight; near.g += _WireGiHalfG.Load(q) * weight; near.b += _WireGiHalfB.Load(q) * weight;
                near.seen += weight; share += face.w * weight;
            }
            if (near.seen <= 0) discard; // (an edge: left to the pass that works it out here)
            light = WireGiTurned(near, n); mirrored = WireGiTurned(near, m); share /= near.seen;
            }
            const float3 grey = float3(0.2126, 0.7152, 0.0722);
            // under an open sky all the shine, in a shut room next to none
            float shine = saturate(dot(mirrored, grey) / max(dot(_Ambient.rgb, grey), 1e-4));
            _WireSkyShineOut[p.xy] = share > 0 ? lerp(1, shine, share * _WireGiCentre.w) : 1;
            light = lerp(_WireGiSky.rgb, share > 0 ? light : 0, share);
            float4 surface = _CameraGBufferTexture0.Load(p);
            float3 ambient = surface.rgb * surface.a * _Ambient.rgb;
            float3 kept = max(0, surface.rgb * Bounced(surface.a, surface.rgb));
            float3 shown = kept * WireGiTinted(max(0, light)); // (WireGi.cginc)
            return (shown - ambient) * _WireGiCentre.w;
        }
        ENDCG

        // what the half-size picture covers, marked in a depth buffer of its own
        Pass
        {
            BlendOp Add
            ZWrite On
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            float4 frag(float4 at : SV_Position) : SV_Target { return float4(Change(at, false), 0); }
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
        // the half-size picture the first pass reads
        Pass
        {
            Blend Off
            ColorMask RGBA
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            struct Half { float4 r : SV_Target0; float4 g : SV_Target1; float4 b : SV_Target2; float4 n : SV_Target3; };

            Half frag(float4 at : SV_Position)
            {
                Half o = (Half)0;
                o.n.w = -1;
                int2 p = min((int2)at.xy * 3, (int2)_Screen.xy - 1);
                float d = _WireSkyDepth.Load(int3(p, 0));
                if (d <= 0) return o;
                float3 off = Built(p), light, unused;
                float share = WireGiArrives(Place(p, d), off, off, off, light, unused);
                o.r = wireGiShape.r; o.g = wireGiShape.g; o.b = wireGiShape.b; o.n = float4(off, share);
                return o;
            }
            ENDCG
        }
        // the rest (edges): only there, so the card runs the full work on nothing else
        Pass
        {
            BlendOp Add
            ZTest NotEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5

            [earlydepthstencil]
            float4 frag(float4 at : SV_Position) : SV_Target { return float4(Change(at, true), 0); }
            ENDCG
        }
    }
}
