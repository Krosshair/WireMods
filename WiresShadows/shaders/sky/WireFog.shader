// Valheim's fog is one colour wherever you stand, so in a cave or a closed house the far end faded to
// something brighter than GI lights anything there. Fog is lit air: where GI gives the air less than air
// in the open gets, the fog's colour is taken down by as much (WireGi.cginc, WireGiFogLit). Valheim's own
// fog pass draws first
// (color = lerp(color, fog colour, 1 - left)); what is taken out here is colour x (1 - left) x (1 - lit),
// which leaves it open air unchanged and never brightens anything.
Shader "Hidden/WireFog"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "WireGi.cginc"
        Texture2D<float> _WireSkyDepth;
        Texture2D<float2> _WireFogLight; // a quarter as wide and high: x how lit the fog along a ray is, y how far it goes
        float4x4 _InvViewProj;
        float4 _Screen;                  // pixels
        float4 _WireFog;                 // x density, y where linear fog starts, z ends, w mode: 0 linear, 1 exp, 2 exp2
        float4 _WireFogColour;           // linear; black: Valheim draws no fog

        float4 vert(uint id : SV_VertexID) : SV_Position
        {
            return float4((id << 1 & 2) * 2.0 - 1.0, (id & 2) * 2.0 - 1.0, 0, 1);
        }

        // as Valheim's fog pass has it: how far in front of the near plane, and how much of the picture is left
        float Distance(float d) { return Linear01Depth(d) * _ProjectionParams.z - _ProjectionParams.y; }
        float Left(float z)
        {
            if (_WireFog.w < 0.5) return saturate((_WireFog.z - z) / max(_WireFog.z - _WireFog.y, 1e-4));
            float k = _WireFog.x * max(z, 0);
            return saturate(exp2(_WireFog.w < 1.5 ? -k : -k * k));
        }
        // the distance at which that much is left
        float At(float left)
        {
            if (_WireFog.w < 0.5) return _WireFog.z - left * (_WireFog.z - _WireFog.y);
            float k = -log2(max(left, 1e-6));
            return (_WireFog.w < 1.5 ? k : sqrt(k)) / max(_WireFog.x, 1e-6);
        }
        ENDCG

        // how lit: the air at four places along the ray, each standing for the same share of the fog
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            float2 frag(float4 at : SV_Position) : SV_Target
            {
                // of the block this pixel covers, the nearest and the farthest by turns, so that either
                // side of an edge finds one of its own beside it
                int2 corner = int2(at.xy) * 4;
                bool nearest = (int(at.x) + int(at.y)) & 1;
                float d = 0;
                int2 from = corner;
                for (int i = 0; i < 4; i++)
                {
                    int2 p = min(corner + int2(i & 1, i >> 1) * 2 + 1, int2(_Screen.xy) - 1);
                    float here = _WireSkyDepth.Load(int3(p, 0));
                    if (here > 0 && (d == 0 || (nearest ? here > d : here < d))) { d = here; from = p; }
                }
                if (d == 0) return float2(1, 60000); // sky
                float far = Distance(d), fogged = 1 - Left(far);
                // no fog colour, or under one step of the picture
                if (max(_WireFogColour.r, max(_WireFogColour.g, _WireFogColour.b)) <= 0 || fogged < 1.0 / 256) return float2(1, far);
                float4 world = mul(_InvViewProj, float4((from + 0.5) / _Screen.xy * 2 - 1, d, 1));
                float3 ray = world.xyz / world.w - _WorldSpaceCameraPos;
                float lit = 0;
                [loop] for (int i = 0; i < 4; i++)
                {
                    float along = (At(1 - (i + 0.5) / 4 * fogged) + _ProjectionParams.y) / (far + _ProjectionParams.y);
                    lit += WireGiFogLit(_WorldSpaceCameraPos + ray * saturate(along));
                }
                return float2(lit / 4, far);
            }
            ENDCG
        }

        // the part of the fog's colour that has no light behind it, back out of the picture
        Pass
        {
            ColorMask RGB
            BlendOp RevSub
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            float4 frag(float4 at : SV_Position) : SV_Target
            {
                float d = _WireSkyDepth.Load(int3(at.xy, 0));
                if (d <= 0) return 0;
                float z = Distance(d);
                // from the four round it, by closeness on screen and in distance
                float2 t = at.xy / 4 - 0.5, f = frac(t);
                int2 base = int2(floor(t));
                uint w, h;
                _WireFogLight.GetDimensions(w, h);
                float lit = 0, sum = 0;
                for (int i = 0; i < 4; i++)
                {
                    int2 o = int2(i & 1, i >> 1);
                    float2 there = _WireFogLight.Load(int3(clamp(base + o, 0, int2(w, h) - 1), 0));
                    float2 side = o ? f : 1 - f;
                    float weight = (side.x * side.y + 1e-3) / (abs(there.y - z) / max(z, 1) + 1e-3);
                    lit += there.x * weight;
                    sum += weight;
                }
                return float4(_WireFogColour.rgb * (1 - Left(z)) * (1 - lit / sum), 0);
            }
            ENDCG
        }
    }
}
