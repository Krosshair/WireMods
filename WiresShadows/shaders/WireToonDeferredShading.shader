// Valheim's deferred lighting shader (ToonDeferredShading2017), rebuilt from
// its compiled code: Unity's standard deferred light pass with a minimal
// GGX-style specular and a stepped toon ramp on N.L. Point lights
// whose shadows this mod handles read a cached shadow map instead of Unity's
// per-frame one (see WireShadowFrontBack and the mod's ShadowCache).
Shader "Hidden/WireToonDeferredShading"
{
    Properties
    {
        _LightTexture0 ("", any) = "" {}
        _LightTextureB0 ("", 2D) = "" {}
        _ShadowMapTexture ("", any) = "" {}
        _SrcBlend ("", Float) = 1
        _DstBlend ("", Float) = 1
        // Present: this shader reads the sized map pools (the mod checks for it).
        _WireTieredShader ("", Float) = 1
    }
    SubShader
    {
        // Pass 1: lighting pass
        Pass
        {
            ZWrite Off
            Blend [_SrcBlend] [_DstBlend]

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_lightpass
            #pragma multi_compile ___ UNITY_HDR_ON
            #pragma multi_compile _ WIRE_SMOOTH_POINT WIRE_SMOOTH_ALL
            // Only while the tiled lights copy Unity's falloff (ShadowCache.Tiled). A pixel shader
            // that can write a buffer loses early depth/stencil rejection on D3D11, so normal play
            // uses the variant without it.
            #pragma multi_compile _ WIRE_CAPTURE
            #pragma exclude_renderers nomrt

            #include "UnityCG.cginc"
            #include "UnityDeferredLibrary.cginc"

            #define WIRE_EYE _WireReceiverEye.xyz
            #include "WireLightShared.cginc"
            #include "WireFalloff.cginc"

            // Wire's Shadows: the sunlight Valheim's own clouds hold back. The cloud pattern, its drift and its
            // opacity are worked out as Valheim's cloud shader does (Custom/Clouds, read from its compiled code),
            // where the ray from the surface to the sun (or moon) meets the cloud dome.

            sampler2D _WireCloudTex, _WireCloudRainTex, _WireCloudRefractTex;
            float4 _WireCloudCentre;    // xyz: the dome's centre, w: 1 while cloud shadows are on
            float4 _WireCloudRadii;     // x: the dome's radius across, y: its height (m)
            float4 _WireCloudClear;     // x: _UVScale, y: _Opacity
            float4 _WireCloudRain;      // x: _RainUVScale, y: _Rain * _RainOpacity
            float4 _WireCloudRefract;   // x: _RefractionScale, y: _RefractionIntensity, z: _RefractionSpeed
            float4 _CloudOffset;        // Valheim's wind drift (EnvMan)

            // how opaque the cloud over world xz is. 2500 and 1731: the two layers' drift speeds in Valheim's shader
            float WireCloudAlpha(float2 xz)
            {
                float4 n = tex2Dlod(_WireCloudRefractTex, float4(xz * _WireCloudRefract.x + float2(0, _Time.x * _WireCloudRefract.z), 0, 0));
                float2 wobble = (float2(n.r * n.a, n.g) * 2 - 1) * _WireCloudRefract.y;
                float2 a = (xz - _CloudOffset.xz * 2500) * _WireCloudClear.x + wobble;
                float2 b = (xz - _CloudOffset.xz * 1731) * _WireCloudClear.x + wobble;
                float alpha = saturate(tex2Dlod(_WireCloudTex, float4(a, 0, 0)).a * tex2Dlod(_WireCloudTex, float4(b, 0, 0)).a * _WireCloudClear.y);
                // Valheim draws the rain layer solid long before it is thick (in the Ashlands the whole sky), so under
                // it the sun is held back as far as the layer is thick, not as far as it is drawn
                [branch] if (_WireCloudRain.y > 0)
                {
                    a = (xz - _CloudOffset.xz * 2500) * _WireCloudRain.x + wobble;
                    b = (xz - _CloudOffset.xz * 1731) * _WireCloudRain.x + wobble;
                    float thick = tex2Dlod(_WireCloudRainTex, float4(a, 0, 0)).a * tex2Dlod(_WireCloudRainTex, float4(b, 0, 0)).a;
                    alpha = lerp(alpha, thick, saturate(_WireCloudRain.y));
                }
                return alpha;
            }

            // the share of the sun's light that reaches wpos past the clouds
            float WireCloudLight(float3 wpos, float3 toSun)
            {
                if (_WireCloudCentre.w == 0) return 1;
                float3 radii = _WireCloudRadii.xyx;
                float3 o = (wpos - _WireCloudCentre.xyz) / radii, d = toSun / radii;
                float c = dot(o, o) - 1;
                if (c >= 0 || toSun.y <= 0) return 1;          // above the clouds (dungeons), or no light from above
                float a = dot(d, d), h = dot(o, d);
                float t = (sqrt(h * h - a * c) - h) / a;
                float2 at = wpos.xz + toSun.xz * t;
                // the dome's rim fades out, as its mesh coordinates do (0.4 to 0.5 from their middle)
                float rim = 0.5 * length((at - _WireCloudCentre.xz) / _WireCloudRadii.x);
                float held = WireCloudAlpha(at) * (1 - smoothstep(0.4, 0.5, rim));
                // vapour, not a wall: a thin cloud holds back a quarter of that, a thick one half
                return 1 - held * lerp(0.25, 0.5, held);
            }

            // the falloff copy (frag), while the mod is taking it
            #ifdef WIRE_CAPTURE
            RWStructuredBuffer<float> _WireAttenCapture : register(u1);
            float _WireCapturing;
            #endif

            // Which slot this light has: found once per vertex of the light's
            // volume (the same for all of them), not once per pixel. By where
            // each slotted light is this frame, exactly: a light without a
            // slot next to one with (a hearth's small light) mustn't borrow
            // its map.
            float WireFindSlot()
            {
                int count = (int)_WireShadowCount;
                [loop]
                for (int i = 0; i < count; i++)
                {
                    float3 offset = _LightPos.xyz - _WireSlots[i].now.xyz;
                    if (dot(offset, offset) < 1e-5)
                        return i;
                }
                return -1;
            }

            struct wire_v2f
            {
                float4 pos : SV_POSITION;
                float4 uv : TEXCOORD0;
                float3 ray : TEXCOORD1;
                nointerpolation float slot : TEXCOORD2;
            };

            wire_v2f vert(float4 vertex : POSITION, float3 normal : NORMAL)
            {
                unity_v2f_deferred d = vert_deferred(vertex, normal);
                wire_v2f o;
                o.pos = d.pos;
                o.uv = d.uv;
                o.ray = d.ray;
                o.slot = -1;
                #if defined(POINT) && !defined(SHADOWS_CUBE)
                // lit by the tiled pass with every other light at once: this one adds nothing. It still
                // has to cover its pixels: Unity marked them in the stencil for this light, and only this
                // draw clears the marks. Left behind, they cut pieces out of the next light.
                if (WireIsTiled(_LightPos.xyz)) o.slot = -2;
                else
                #endif
                #if (defined(POINT) || defined(POINT_COOKIE)) && !defined(SHADOWS_CUBE)
                o.slot = WireFindSlot();
                #endif
                return o;
            }

            #if (defined(POINT) || defined(POINT_COOKIE)) && defined(SHADOWS_CUBE)
            // UnityDeferredCalculateLightParams for a point light, without its shadow: that one is read
            // later, the mod's way (CalculateLight)
            void WireUnityLightParams(unity_v2f_deferred i, out float3 outWorldPos, out float2 outUV,
                out half3 outLightDir, out float outAtten, out float outFadeDist)
            {
                i.ray = i.ray * (_ProjectionParams.z / i.ray.z);
                float2 uv = i.uv.xy / i.uv.w;
                float depth = Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
                float4 vpos = float4(i.ray * depth, 1);
                float3 wpos = mul(unity_CameraToWorld, vpos).xyz;
                float3 tolight = wpos - _LightPos.xyz;
                float atten = tex2D(_LightTextureB0, (dot(tolight, tolight) * _LightPos.w).rr).r;
                #if defined(POINT_COOKIE)
                atten *= texCUBEbias(_LightTexture0, float4(mul(unity_WorldToLight, half4(wpos, 1)).xyz, -8)).w;
                #endif
                outWorldPos = wpos;
                outUV = uv;
                outLightDir = -normalize(tolight);
                outAtten = atten;
                outFadeDist = UnityComputeShadowFadeDistance(wpos, vpos.z);
            }
            #endif

            half4 CalculateLight(unity_v2f_deferred i, int slot)
            {
                float3 wpos;
                float2 uv;
                float atten, fadeDist;
                half3 lightDir;
                #if (defined(POINT) || defined(POINT_COOKIE)) && defined(SHADOWS_CUBE)
                WireUnityLightParams(i, wpos, uv, lightDir, atten, fadeDist);
                #else
                UnityDeferredCalculateLightParams(i, wpos, uv, lightDir, atten, fadeDist);
                #endif
                #if defined(POINT) || defined(POINT_COOKIE)
                float2 pixel = fwidth(uv); // before the early return: neighbouring pixels take part
                #endif
                // Out of the light's reach (the sphere covers pixels far behind or in front of it):
                // everything below is multiplied by atten, so the answer is 0 without reading anything.
                // Not for the sun: its atten is the shadow mask, and waiting on that read before the
                // G-buffer ones made its full-screen pass slower than reading all of them at once.
                #if !defined(DIRECTIONAL) && !defined(DIRECTIONAL_COOKIE)
                if (atten <= 0)
                    return half4(0, 0, 0, 1);
                #endif
                #if defined(POINT) || defined(POINT_COOKIE)
                // Unity's falloff swapped for the other one, keeping what else is in atten (a cookie)
                [branch] if (_WireInverseSquare > 0)
                {
                    float3 from = wpos - _LightPos.xyz;
                    float at = dot(from, from) * _LightPos.w;
                    atten *= lerp(1, WireInverseSquare(at, _LightPos.w) / max(tex2Dlod(_LightTextureB0, float4(at, at, 0, 0)).r, 1e-4), _WireInverseSquare);
                }
                #endif

                half4 gbuffer0 = tex2D(_CameraGBufferTexture0, uv);
                half4 gbuffer1 = tex2D(_CameraGBufferTexture1, uv);
                half4 gbuffer2 = tex2D(_CameraGBufferTexture2, uv);
                float3 normal = normalize(gbuffer2.rgb * 2 - 1);
                float3 cameraRelative = wpos - unity_CameraToWorld._m03_m13_m23;
                float3 faceNormal = normal; // only cached shadows (slot) read it, set there
                #if (defined(POINT) || defined(POINT_COOKIE)) && !defined(SHADOWS_CUBE)
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv);
                if (slot >= 0)
                {
                    cameraRelative = WireReconstructReceiver(uv, raw);
                    faceNormal = WireFaceNormal(uv, pixel, raw, cameraRelative, WIRE_SIDE_DEPTHS(uv, pixel));
                }
                else
                {
                    float depth = Linear01Depth(raw);
                    float3 viewPos = i.ray * (_ProjectionParams.z / i.ray.z) * depth;
                    cameraRelative = mul((float3x3)unity_CameraToWorld, viewPos);
                }
                #endif
                #if (defined(POINT) || defined(POINT_COOKIE)) && defined(SHADOWS_CUBE)
                // Unity's own map, read the mod's way (WireUnityCube), only where the light faces the surface
                if (dot(normal, lightDir) > 0)
                {
                    float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv);
                    cameraRelative = WireReconstructReceiver(uv, raw);
                    faceNormal = WireFaceNormal(uv, pixel, raw, cameraRelative, WIRE_SIDE_DEPTHS(uv, pixel));
                    float realtime = WireUnityCube(WireLightRelative(cameraRelative, _LightPos.xyz), normal, faceNormal);
                    atten *= UnityMixRealtimeAndBakedShadows(realtime, UnityDeferredSampleShadowMask(uv), UnityComputeShadowFade(fadeDist));
                }
                #endif
                // Valheim's sun shadows are 0.8 strong: a fifth of the sunlight gets into them. That
                // stays, but not the sun's glint, which at a fifth still shone white indoors.
                #if defined(DIRECTIONAL) && defined(SHADOWS_SCREEN)
                if (_LightShadowData.r < 1)
                    wireSourceSeen = saturate((atten - _LightShadowData.r) / (1 - _LightShadowData.r));
                #endif
                // nor when the haze at the horizon has swallowed the sun: Valheim's sky fades it out by
                // its height alone (skybox.mat: _FogHeightMin 0.05, _FogHeightMax 0.6). Clouds dim it
                // below, with the rest of its light.
                #if defined(DIRECTIONAL) || defined(DIRECTIONAL_COOKIE)
                wireSourceSeen *= smoothstep(0.05, 0.6, lightDir.y);
                #endif
                // after the shadow distance fade, so the clouds reach as far as the land does
                #if defined(DIRECTIONAL) || defined(DIRECTIONAL_COOKIE)
                atten *= WireCloudLight(wpos, lightDir);
                #endif
                return half4(WireShade(gbuffer0, gbuffer1, normal, faceNormal, cameraRelative, lightDir, atten, _LightColor.rgb, slot, _LightPos.xyz), 1);
            }

            #ifdef UNITY_HDR_ON
            half4
            #else
            fixed4
            #endif
            frag(wire_v2f w) : SV_Target
            {
                #if defined(POINT) && !defined(SHADOWS_CUBE) && defined(WIRE_CAPTURE)
                // Copying Unity's point light falloff for the tiled pass (WireTiledLights): its
                // texture is only bound here, in Unity's own light pass. Each pixel writes the one
                // sample its column stands for (256 of them); identical values, so no order matters.
                if (_WireCapturing > 0.5)
                {
                    uint k = (uint)w.pos.x & 255;
                    float u = k / 255.0;
                    _WireAttenCapture[k] = tex2Dlod(_LightTextureB0, float4(u, u, 0, 0)).r;
                }
                #endif
                #if defined(POINT) && !defined(SHADOWS_CUBE)
                if (w.slot < -1.5)
                {
                    #ifdef UNITY_HDR_ON
                    return 0;
                    #else
                    return 1; // exp2(-0): the LDR buffer is multiplied
                    #endif
                }
                #endif
                unity_v2f_deferred i;
                i.pos = w.pos;
                i.uv = w.uv;
                i.ray = w.ray;
                // Only point lights have a map. Everywhere else the slot is a fixed -1, so the
                // compiler leaves the whole cached-shadow code (every map) out
                // of this variant: the sun's full-screen pass would carry all of it, unused.
                #if (defined(POINT) || defined(POINT_COOKIE)) && !defined(SHADOWS_CUBE)
                int slot = (int)w.slot;
                #else
                const int slot = -1;
                #endif
                half4 c = CalculateLight(i, slot);
                #ifdef UNITY_HDR_ON
                return c;
                #else
                return exp2(-c);
                #endif
            }
            ENDCG
        }

        // Pass 2: final decode pass (LDR), as in Unity's deferred shading
        Pass
        {
            ZTest Always Cull Off ZWrite Off
            Stencil
            {
                ref [_StencilNonBackground]
                readmask [_StencilNonBackground]
                compback equal
                compfront equal
            }

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma exclude_renderers nomrt

            #include "UnityCG.cginc"

            sampler2D _LightBuffer;
            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 texcoord : TEXCOORD0;
            };

            v2f vert(float4 vertex : POSITION, float2 texcoord : TEXCOORD0)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(vertex);
                o.texcoord = texcoord.xy;
                #ifdef UNITY_SINGLE_PASS_STEREO
                o.texcoord = TransformStereoScreenSpaceTex(o.texcoord, 1.0f);
                #endif
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return -log2(tex2D(_LightBuffer, i.texcoord));
            }
            ENDCG
        }
    }
    Fallback Off
}
