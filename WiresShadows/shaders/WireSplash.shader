// Wire's Shadows: Unity's Particles/Standard Surface as Valheim uses it for see-through things (blood,
// poison, water splashes, ooze, feathers, webs), with Global illumination's light in place of the flat
// ambient light. The surface itself is Unity's, from its own include. Rocks, splinters and leaves use
// the same Valheim shader but are drawn with the world, where the light is swapped already: they
// keep Valheim's.
Shader "Wire/Splash"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _MetallicGlossMap ("Metallic", 2D) = "white" {}
        [Gamma] _Metallic ("Metallic", Range(0, 1)) = 0
        _Glossiness ("Smoothness", Range(0, 1)) = 0.5
        _BumpScale ("Scale", Float) = 1
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _EmissionColor ("Color", Color) = (0,0,0,1)
        _EmissionMap ("Emission", 2D) = "white" {}
        _BlendOp ("__blendop", Float) = 0
        _SrcBlend ("__src", Float) = 1
        _DstBlend ("__dst", Float) = 0
        _ZWrite ("__zw", Float) = 1
        _Cull ("__cull", Float) = 2
        _SoftParticleFadeParams ("__softparticlefadeparams", Vector) = (0,0,0,0)
        _CameraFadeParams ("__camerafadeparams", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "IgnoreProjector"="True" "PreviewType"="Plane" "PerformanceChecks"="False" }
        BlendOp [_BlendOp]
        Blend [_SrcBlend] [_DstBlend]
        ZWrite [_ZWrite]
        Cull [_Cull]

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            BlendOp Add
            Blend One Zero
            ZWrite On
            Cull Off

            CGPROGRAM
            #pragma target 3.5
            #pragma multi_compile_local _ _ALPHABLEND_ON
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:vertInstancingSetup
            #pragma vertex vertParticleShadowCaster
            #pragma fragment fragParticleShadowCaster
            #include "UnityStandardParticleShadow.cginc"
            ENDCG
        }

        CGPROGRAM
        #pragma surface surf Wire nolightmap nometa noforwardadd keepalpha exclude_path:deferred exclude_path:prepass vertex:vert nofog finalcolor:Fogged
        #pragma skip_variants SHADOWS_SCREEN SHADOWS_SHADOWMASK LIGHTMAP_SHADOW_MIXING
        #pragma multi_compile_instancing
        #pragma instancing_options procedural:vertInstancingSetup
        #pragma target 4.5
        #pragma multi_compile _ SOFTPARTICLES_ON
        #pragma multi_compile_local _ _ALPHABLEND_ON
        #pragma multi_compile_local _ _NORMALMAP
        #pragma multi_compile_local _ _EMISSION
        #pragma multi_compile_local _ _FADING_ON
        #include "UnityStandardParticles.cginc"
        #ifndef SHADER_TARGET_SURFACE_ANALYSIS
            #include "WireGi.cginc"
            #include "WireSunShadow.cginc"
            #include "WireLampShadow.cginc"
        #endif

        // Valheim's fog is always on and exponential. No fog keyword: Unity strips those from bundles.
        static float3 s_at;
        static float s_lit = 1; // how lit the fog in front of it is
        void Fogged(Input i, SurfaceOutputStandard s, inout fixed4 c)
        {
            float near = _ProjectionParams.y, far = _ProjectionParams.z;
            float away = max((dot(_WorldSpaceCameraPos - s_at, UNITY_MATRIX_V[2].xyz) - near) * far / (far - near), 0);
            float left = saturate(exp2(-away * unity_FogParams.y));
            c.rgb = lerp(unity_FogColor.rgb * s_lit, c.rgb, left);
        }

        half4 LightingWire(SurfaceOutputStandard s, float3 viewDir, UnityGI gi) { return LightingStandard(s, viewDir, gi); }
        void LightingWire_GI(SurfaceOutputStandard s, UnityGIInput data, inout UnityGI gi)
        {
            LightingStandard_GI(s, data, gi);
            s_at = data.worldPos;
            #if !defined(SHADER_TARGET_SURFACE_ANALYSIS) && UNITY_SHOULD_SAMPLE_SH
                float3 valheims = UNITY_LIGHTMODEL_AMBIENT.rgb; // the lamps Unity folds in beside it stay
                float3 around = WireGiAround(data.worldPos, valheims);
                s_lit = WireGiFogFrom(around, valheims);
                gi.indirect.diffuse = max(0, gi.indirect.diffuse + (around - valheims) * s.Occlusion);
            #endif
            #if !defined(SHADER_TARGET_SURFACE_ANALYSIS)
            if (_WireGiCentre.w <= 0) return;
            // in the shade like anything else: the sun, and the lamps Unity lights at the corners
            if (_WorldSpaceLightPos0.w == 0) gi.light.color *= WireSunShadow(data.worldPos);
                // (they are part of the ambient here; VERTEXLIGHT_ON is only known at the corners)
                float3 blocked = 0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    if (!any(unity_LightColor[k].rgb)) continue;
                    float3 lamp = float3(unity_4LightPosX0[k], unity_4LightPosY0[k], unity_4LightPosZ0[k]), to = lamp - data.worldPos;
                    float d2 = max(dot(to, to), 0.000001);
                    float3 light = unity_LightColor[k].rgb * (max(0, dot(s.Normal, to * rsqrt(d2))) / (1 + d2 * unity_4LightAtten0[k]));
                    [branch] if (any(light)) blocked += light * (1 - WireLampSeen(WireLampMap(lamp), data.worldPos));
                }
                gi.indirect.diffuse = max(0, gi.indirect.diffuse - blocked * s.Occlusion);
            #endif
        }
        ENDCG
    }
    Fallback Off
}
