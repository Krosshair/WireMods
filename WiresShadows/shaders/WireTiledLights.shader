// Wire's Shadows: every point light in one pass. Unity draws each point light on its own, a sphere
// over the screen that reads the G-buffer again and adds itself on top; where several overlap (a
// hearth, sconces and torches in one room) each pixel is lit over and over. Here each pixel reads
// the G-buffer once and adds every light that reaches its 16 x 16 tile (WireTiledLights.compute),
// each by exactly the same lighting as Unity's pass (WireShade, WireLightShared.cginc) and the
// falloff Unity uses (_WireAtten: Unity's own falloff texture, copied from its light pass).
Shader "Hidden/WireTiledLights"
{
    SubShader
    {
        Pass
        {
            ZWrite Off ZTest Always Cull Off
            Blend [_WireSrc] [_WireDst]

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ WIRE_LDR
            #pragma multi_compile _ WIRE_SMOOTH_POINT WIRE_SMOOTH_ALL
            #include "UnityCG.cginc"
            // The camera-relative inverse projection is shared by both light passes.
            #define WIRE_EYE _WireReceiverEye.xyz
            #define WIRE_TILED_TIER_BRANCH 1
            #define WIRE_TILED_PIXEL_PREP 1
            #include "WireLightShared.cginc"
            #include "WireFalloff.cginc"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            StructuredBuffer<float4> _WireTiledColor;   // rgb: Unity's _LightColor, w: shadow slot (-1 none)
            StructuredBuffer<uint> _WireTileLights;
            sampler2D _WireAtten;
            float4 _WireTiledScreen; // width, height, tiles across, light count
            float4 _WireTiledBox; // the box round every light, 0 to 1 of the screen, y up: min x, min y, max x, max y

            struct v2f { float4 pos : SV_POSITION; float4 screen : TEXCOORD0; };

            // one rectangle over the box round the lights (the rest of the screen has no light to add); where each pixel is on screen exactly as Unity's own
            // light pass has it (vert_deferred, UnityDeferredLibrary.cginc: ComputeScreenPos, which
            // turns by _ProjectionParams.x, -1 when Unity draws flipped): 0,0 the bottom left of the view
            v2f vert(uint id : SV_VertexID)
            {
                v2f o;
                // the two triangles of the rectangle: corners 0,0 1,0 0,1 and 0,1 1,0 1,1
                float2 c = float2((0x32u >> id) & 1, (0x2Cu >> id) & 1);
                float2 uv = lerp(_WireTiledBox.xy, _WireTiledBox.zw, c);
                // ComputeScreenPos turns y by _ProjectionParams.x, so it is turned back here
                o.pos = float4(uv.x * 2 - 1, (uv.y * 2 - 1) * _ProjectionParams.x, 0.5, 1);
                o.screen = ComputeScreenPos(o.pos);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float2 uv = i.screen.xy / i.screen.w;
                float2 pixel = fwidth(uv); // out here: derivatives don't go in the branch below

                float d = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0));
                #if defined(UNITY_REVERSED_Z)
                    bool sky = d <= 0;
                #else
                    bool sky = d >= 1;
                #endif
                float3 c = 0;
                uint2 px = (uint2)min(uv * _WireTiledScreen.xy, _WireTiledScreen.xy - 1); // the tile in the same y-up screen as the lights' boxes
                uint tile = ((px.y / 16) * (uint)_WireTiledScreen.z + px.x / 16) * 64;
                uint n = sky ? 0 : _WireTileLights[tile];
                bool overflow = n > 63; if (overflow) n = (uint)_WireTiledScreen.w; if (n > 0)
                {
                    // where this pixel is: along its ray to its eye depth, by the camera's own
                    // matrices (the mod's; Unity's built-in ones aren't the camera's at this point)
                    float3 cameraRelative = WireReconstructReceiver(uv, d);
                    half4 g0 = tex2D(_CameraGBufferTexture0, uv);
                    half4 g1 = tex2D(_CameraGBufferTexture1, uv);
                    float3 normal = normalize(tex2D(_CameraGBufferTexture2, uv).rgb * 2 - 1);
                    float3 faceNormal = WireFaceNormal(uv, pixel, d, cameraRelative, WIRE_SIDE_DEPTHS(uv, pixel));
                    float3 eyeVec = normalize(cameraRelative);
                    float perceptualRoughness = 1 - g1.a;
                    float roughness = perceptualRoughness * perceptualRoughness;
                    float a2 = roughness * roughness;
                    float nv = saturate(dot(normal, -eyeVec));
                    float v5 = 1 - nv;
                    v5 = v5 * v5 * v5 * v5 * v5;
                    // The original ramp is exactly zero for nl==0. Guard the
                    // finite, bounded inputs so unusual NaN/overflow cases
                    // still go through the original arithmetic.
                    bool safe = all(isfinite(g0)) && all(isfinite(g1)) &&
                        all(isfinite(normal)) && all(isfinite(eyeVec)) &&
                        all(abs(g0)<=1) && all(abs(g1)<=1);
                    [loop]
                    for (uint k = 0; k < n; k++)
                    {
                        uint l = overflow ? k : _WireTileLights[tile + 1 + k];
                        float4 pr = _WireTiledPos[l];
                        float3 tolight = WireLightRelative(cameraRelative, pr.xyz);
                        float att = dot(tolight, tolight) * pr.w;
                        if (att >= 1) continue; // out of its reach
                        float atten = tex2Dlod(_WireAtten, float4(att, att, 0, 0)).r;
                        [branch] if (_WireInverseSquare > 0) atten = lerp(atten, WireInverseSquare(att, pr.w), _WireInverseSquare);
                        if (atten <= 0) continue;
                        float4 lc = _WireTiledColor[l];
                        float3 lightDir=-normalize(tolight);
                        float nl=saturate(dot(normal,lightDir));
                        [branch] if(safe && nl==0 && all(isfinite(lightDir)) &&
                            all(abs(lc.rgb)<=1e10) && atten<=1e10) continue;
                        c += WireShadePrepared(g0, g1, normal, faceNormal, cameraRelative, lightDir, atten, lc.rgb, (int)lc.w, pr.xyz, eyeVec, perceptualRoughness, roughness, a2, nv, v5);
                    }
                }
                // nothing to add here (sky, or no light reaches this tile): skip the blend's read and write of the light buffer
                if (n == 0) discard;
                #ifdef WIRE_LDR
                    return exp2(-float4(c, 0)); // the light buffer's own encoding, multiplied in
                #else
                    return float4(c, 0);
                #endif
            }
            

ENDCG
        }
    }
    Fallback Off
}
