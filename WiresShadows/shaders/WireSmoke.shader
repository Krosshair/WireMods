// Wire's Shadows: Valheim's Lux Lit Particles/ Bumped (fire and chimney smoke, steam, dust, ground mist)
// with Global illumination's light in place of the flat ambient light, read at each particle's
// corners. Fire smoke comes in puffs 4 m across, which stick out through roofs: those alone (_WireSmoke)
// read GI and the sun's shadow per pixel. The rest take both at their corners, the sun's shadow too
// whatever the material says, so none is lit by the sun indoors. All have fire and lamp light blocked
// by the cached shadow cubes as on walls: a furnace's fire doesn't light the smoke beside it. Otherwise Valheim's shader as compiled: the same lights,
// wrapped and through-lit shading, fades, sky mask and fog.
// The keywords are the ones Valheim's materials carry (Lux reuses SpeedTree's names):
//   GEOM_TYPE_BRANCH lights per pixel, GEOM_TYPE_FROND the sun's shadows, GEOM_TYPE_MESH those per
//   pixel, GEOM_TYPE_BRANCH_DETAIL ambient per pixel, EFFECT_HUE_VARIATION a colour texture.
Shader "Wire/Smoke"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Normal (RG) Depth (B) Alpha (A)", 2D) = "white" {}
        _AlbedoMap ("Albedo (RGB)", 2D) = "white" {}
        _EmissionColor ("Emission Color", Color) = (1,1,1,1)
        _EmissionMap ("Emission (RGB) Alpha (A)", 2D) = "white" {}
        _EmissionScale ("Emission Scale", Float) = 1
        [HideInInspector] _WireCorners ("Lit at the corners by all 8 lamps", Float) = 0
        _InvFade ("Soft Particles Factor", Range(0.01, 3)) = 1
        _CamFadeDistance ("Near (X) Far (Y) FarRange (Z)", Vector) = (4,150,25,0)
        _WrappedDiffuse ("Wrapped Diffuse", Range(0, 1)) = 0.2
        _Translucency ("Translucency", Range(0, 1)) = 0.5
        _AlphaInfluence ("Depth Influence", Range(0, 4)) = 1
        _ShadowExtrude ("Extrude", Range(0, 10)) = 1
        _ShadowDensity ("Casted Shadows Density", Range(0.5, 2)) = 1
        [MaterialToggle] _SkyMask ("SkyMask", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }

        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_ST, _Color;
        ENDCG

        Pass
        {
            Tags { "LightMode"="Vertex" }
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            ZWrite Off
            Cull Off

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ GEOM_TYPE_BRANCH
            #pragma multi_compile_local _ GEOM_TYPE_FROND
            #pragma multi_compile_local _ GEOM_TYPE_MESH
            #pragma dynamic_branch_local _ GEOM_TYPE_BRANCH_DETAIL
            #pragma dynamic_branch_local _ EFFECT_HUE_VARIATION
            #pragma dynamic_branch_local _ _EMISSION
            #pragma dynamic_branch_local _ _FLIPBOOK_BLENDING
            #pragma multi_compile _ SOFTPARTICLES_ON
            #include "WireGi.cginc"

            #include "WireLampShadow.cginc"

            #ifdef GEOM_TYPE_BRANCH
                #define PIXEL_LIGHTS 4
            #else
                #define PIXEL_LIGHTS 1
            #endif

            sampler2D _AlbedoMap, _EmissionMap, _NoiseTex, _SkyAlphaTexture;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            #include "WireSunShadow.cginc"
            float4 _CamFadeDistance, _EmissionColor;
            float3 _SkyAlphaPosition;
            float _SkyMask, _WrappedDiffuse, _Translucency, _AlphaInfluence, _ShadowExtrude, _EmissionScale, _InvFade;
            float _WireCorners; // some mist, whose own shader lights it at the corners with all 8 lamps (GiParticles)
            float _WireSmoke;   // set on each puff of fire smoke (GiParticles)
            // Lux's own copy of the ambient light (LuxParticles_AmbientLighting)
            float4 _Lux_SHAr, _Lux_SHAg, _Lux_SHAb, _Lux_SHBr, _Lux_SHBg, _Lux_SHBb;
            float3 _Lux_SHC;
            float _Lux_AmbientMode;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 uv : TEXCOORD0;    // zw: the flipbook's next picture
                float blend : TEXCOORD1;  // and how far on to it
                float4 color : COLOR;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 uv : TEXCOORD0;
                float4 color : COLOR;
                float4 light[PIXEL_LIGHTS] : TEXCOORD1; // to a light (view space), w how much of it gets here
                float4 ambient : TEXCOORD5;             // and the corners' lights; w the sun's shadow there
                float4 world : TEXCOORD6;               // w clip depth, for the fog
                float4 view : TEXCOORD7;                // to the camera; w the flipbook's blend
                float4 screen : TEXCOORD8;              // z eye depth
                nointerpolation float4 maps : TEXCOORD9; // each light's shadow cube, -1: none
                nointerpolation float sun : TEXCOORD10;  // where in Unity's list the sun is
            };

            float3 LuxSH(float3 n)
            {
                float4 a = float4(n, 1), b = n.xyzz * n.yzzx;
                return float3(dot(_Lux_SHAr, a), dot(_Lux_SHAg, a), dot(_Lux_SHAb, a))
                     + float3(dot(_Lux_SHBr, b), dot(_Lux_SHBg, b), dot(_Lux_SHBb, b))
                     + _Lux_SHC * (n.x * n.x - n.y * n.y);
            }
            float3 LuxThreeColours(float3 n)
            {
                return unity_AmbientSky.rgb * saturate(n.y) + unity_AmbientEquator.rgb * (1 - abs(n.y)) + unity_AmbientGround.rgb * saturate(-n.y);
            }

            // Unity's lights with the sun moved first: a lamp can come ahead of it in the list, and its
            // shadow is taken on the first
            int Nth(int k, int sun) { return k == 0 ? sun : k <= sun ? k - 1 : k; }

            // to one of Unity's vertex lights, and how much of it gets here
            float4 Reach(int i, float3 viewPos)
            {
                float3 to = unity_LightPosition[i].xyz - viewPos * unity_LightPosition[i].w;
                float d2 = max(dot(to, to), 0.000001);
                float fall = saturate(4 * ((1 - d2 / unity_LightAtten[i].w) * (1 / (1 + d2 * unity_LightAtten[i].z))));
                return float4(to * rsqrt(d2), fall);
            }
            float Cone(int i, float3 to)
            {
                return unity_LightAtten[i].x != -1 ? saturate(max(dot(to, unity_SpotDirection[i].xyz), 0) - unity_LightAtten[i].x) * unity_LightAtten[i].y : 1;
            }
            // which lamp's shadow cube one of Unity's lights has: the one drawn from where it stands
            float MapOf(int i)
            {
                if (_WireGiCentre.w <= 0 || unity_LightPosition[i].w == 0) return -1;
                return WireLampMap(mul(UNITY_MATRIX_I_V, float4(unity_LightPosition[i].xyz, 1)).xyz);
            }

            // light on the side facing it, wrapped round, and through from the other
            float Lit(float3 to, float3 n)
            {
                return saturate(dot(to, n) * (1 - _WrappedDiffuse) + _WrappedDiffuse) + saturate(dot(to, -n) * _Translucency);
            }

            #if defined(GEOM_TYPE_FROND)
            #endif

            v2f vert(appdata v)
            {
                v2f o;
                float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 view = mul(UNITY_MATRIX_V, float4(world, 1)).xyz;
                o.pos = mul(UNITY_MATRIX_VP, float4(world, 1));
                o.uv = v.uv.xyxy * _MainTex_ST.xyxy + _MainTex_ST.zwzw;
                if (_FLIPBOOK_BLENDING) o.uv.zw = v.uv.zw * _MainTex_ST.xy + _MainTex_ST.zw;
                o.color = v.color * _Color;
                o.color.a *= saturate((-view.z - _ProjectionParams.y) / _CamFadeDistance.x) * saturate((view.z + _CamFadeDistance.y) / _CamFadeDistance.z);
                o.world = float4(world, o.pos.z);
                o.view = float4(normalize(_WorldSpaceCameraPos - world), v.blend);
                o.screen = ComputeScreenPos(o.pos);
                o.screen.z = -view.z;

                bool puff = _WireSmoke > 0.5;
                float3 lights = 0;
                o.maps = -1;
                int sun = 0;
                if (unity_LightPosition[0].w != 0)
                    [unroll] for (int s = 7; s > 0; s--)
                        if (unity_LightPosition[s].w == 0 && any(unity_LightColor[s].rgb)) sun = s;
                o.sun = sun;
                // (by the light's colour, not its reach to this corner: a triangle takes one corner's answer)
                [unroll] for (int k = 0; k < PIXEL_LIGHTS; k++)
                {
                    int l = Nth(k, sun);
                    o.light[k] = Reach(l, view);
                    if (any(unity_LightColor[l].rgb)) o.maps[k] = MapOf(l);
                }
                #ifdef GEOM_TYPE_BRANCH
                if (_WireCorners > 0)
                #endif
                {
                    o.light[0].w *= Cone(sun, o.light[0].xyz);
                    float3 n = normalize(mul(v.normal, (float3x3)mul(unity_WorldToObject, UNITY_MATRIX_I_V)));
                    [unroll] for (int i = 1; i < 8; i++)
                    {
                        int l = Nth(i, sun);
                        float4 to = Reach(l, view);
                        float part = Lit(to.xyz, n) * to.w * Cone(l, to.xyz);
                        if (part > 0) lights += unity_LightColor[l].rgb * (part * WireLampSeen(MapOf(l), world));
                    }
                }

                // per pixel ambient is added there instead
                float3 ambient = 0;
                if (!GEOM_TYPE_BRANCH_DETAIL)
                    ambient = _Lux_AmbientMode == 0 ? UNITY_LIGHTMODEL_AMBIENT.rgb : _Lux_AmbientMode == 1 ? LuxThreeColours(v.normal) : LuxSH(v.normal);
                // GI's own is added per pixel: a card metres across crosses light and shade
                o.ambient.rgb = lights + ambient * (1 - _WireGiCentre.w);
                o.ambient.w = 1;
                #if !(defined(GEOM_TYPE_FROND) && defined(GEOM_TYPE_MESH))
                    if (!puff) o.ambient.w = WireSunShadow(world);
                #endif
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float4 t = tex2D(_MainTex, i.uv.xy);
                if (_FLIPBOOK_BLENDING) t = lerp(t, tex2D(_MainTex, i.uv.zw), i.view.w);
                float3 n;
                n.xy = t.xy * 2 - 1;
                n.z = sqrt(1 - min(dot(n.xy, n.xy), 1));

                float alpha = t.a * i.color.a;
                #ifdef SOFTPARTICLES_ON
                    float scene = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.screen.xy / i.screen.w));
                    alpha *= saturate((scene - i.screen.z) * _InvFade);
                #endif
                if (_SkyMask > 0.5)
                {
                    float2 noise = tex2D(_NoiseTex, i.world.xz).xy;
                    float2 uv = (noise - 0.5) * 0.003 + 0.5 + (i.world.xz - _SkyAlphaPosition.xz) * 0.01;
                    float sky = tex2D(_SkyAlphaTexture, uv).r;
                    float edge = saturate((length(0.5 - uv) - 0.4) * 10.000001);
                    float open = edge * edge * (3 - 2 * edge);
                    alpha = min(alpha, length(i.world.xyz - _SkyAlphaPosition) - sky * 100 < 0.1 ? 1 : open);
                }

                float3 colour = i.color.rgb;
                if (EFFECT_HUE_VARIATION) colour *= tex2D(_AlbedoMap, i.uv.xy).rgb;

                // the particle's normal, turned as the particle is on screen
                float2 turn = ddx_coarse(i.uv.xy);
                turn *= rsqrt(dot(turn, turn));
                n.xy = float2(dot(turn, n.xy), turn.x * n.y - turn.y * n.x);

                // the first light: the sun, when it's there
                float3 c;
                float3 to = i.light[0].xyz;
                int first = (int)i.sun;
                if (unity_LightPosition[first].w == 0)
                {
                    float lit = saturate(dot(to, n) * (1 - _WrappedDiffuse) + _WrappedDiffuse)
                              + saturate(saturate(1 - t.b * _AlphaInfluence) * (dot(to, -n) * _Translucency));
                    c = colour * unity_LightColor[first].rgb * (lit * i.light[0].w);
                    // whatever Valheim's material says, a particle in the shade is in the shade: taken per
                    // pixel on a puff (and where the material asks for that), at the corners on the rest
                    #if defined(GEOM_TYPE_FROND) && defined(GEOM_TYPE_MESH)
                        c *= WireSunShadow(i.world.xyz - (1 - t.b) * i.view.xyz * _ShadowExtrude);
                    #else
                        if (_WireSmoke > 0.5) c *= WireSunShadow(i.world.xyz - (1 - t.b) * i.view.xyz * _ShadowExtrude);
                        else c *= i.ambient.w;
                    #endif
                }
                else c = colour * unity_LightColor[first].rgb * (Lit(to, n) * i.light[0].w * Cone(first, to) * WireLampSeen(i.maps.x, i.world.xyz));
                #ifdef GEOM_TYPE_BRANCH
                    [unroll] for (int k = 1; k < (_WireCorners > 0 ? 1 : 4); k++)
                    {
                        int l = Nth(k, first);
                        c += colour * unity_LightColor[l].rgb * (Lit(i.light[k].xyz, n) * i.light[k].w * Cone(l, i.light[k].xyz) * WireLampSeen(i.maps[k], i.world.xyz));
                    }
                #endif

                c += colour * i.ambient.rgb;
                // per pixel: a card's corners can stick out through a roof into the open
                float3 around = WireGiAround(i.world.xyz, mul((float3x3)UNITY_MATRIX_I_V, n), 0);
                c += colour * around;
                if (GEOM_TYPE_BRANCH_DETAIL)
                    c += colour * (_Lux_AmbientMode == 1 ? LuxThreeColours(n) : LuxSH(n)) * (1 - _WireGiCentre.w);
                if (_EMISSION)
                {
                    float4 e = tex2D(_EmissionMap, i.uv.xy);
                    c += e.rgb * _EmissionScale * _EmissionColor.rgb * e.a;
                }
                // Valheim's fog is always on and exponential. No fog keyword: Unity strips those from bundles.
                float away = max((1 - i.world.w / _ProjectionParams.y) * _ProjectionParams.z, 0);
                c = lerp(unity_FogColor.rgb, c, min(exp2(-away * unity_FogParams.y), 1));
                return float4(c, alpha);
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster
            float _ShadowDensity;
            sampler3D _DitherMaskLOD;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            void vert(appdata v, out float2 uv : TEXCOORD1, out float4 color : COLOR, out float4 pos : SV_POSITION)
            {
                uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                color = v.color;
                pos = UnityApplyLinearShadowBias(UnityClipSpaceShadowCasterPos(v.vertex, v.normal));
            }

            float4 frag(float2 uv : TEXCOORD1, float4 color : COLOR, UNITY_VPOS_TYPE at : SV_Position) : SV_Target
            {
                float a = saturate(tex2D(_MainTex, uv).a * color.a * _Color.a * _ShadowDensity);
                clip(tex3D(_DitherMaskLOD, float3(at.xy * 0.25, a * 0.9375)).a - 0.01);
                return 0;
            }
            ENDCG
        }
    }
    Fallback Off
}
