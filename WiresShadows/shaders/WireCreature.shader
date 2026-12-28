// Valheim's Custom/Creature (deferred + shadow caster) for still, unskinned parts (placed food, mead,
// feasts, trophies), rewritten to read each part's matrices from a buffer so they can be drawn with
// GPU-culled indirect draws, as WirePiece does for pieces.
// Written to follow Valheim's compiled programs op for op (deferred: LIGHTPROBE_SH + UNITY_HDR_ON,
// shadow caster: SHADOWS_DEPTH/CUBE), so the result matches its pixels.
// Left out, and those materials stay Valheim's (Instancing.BatchShader checks them): the noise glow
// (NOISEGLOW), styles (_UseStyles), snow cover and the hue/saturation/value shift while any of them
// is on. With all of them at 0 Valheim's snow cover does nothing and the hue/saturation/value round
// trip only returns the colour it was given (to float rounding), so they are not run here.
Shader "Hidden/WireCreature" {
	Properties {
        [HideInInspector] _WireTextureMask ("", Integer) = 0
        [HideInInspector] _WireArray_MainTex ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_BumpMap ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_EmissionMap ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_MetallicGlossMap ("", 2DArray) = "" {}

		_MainTex ("Albedo (RGB)&&", 2D) = "white" {}
		_Color ("Tint", Vector) = (1,1,1,1)
		_MainTex_ST ("Tiling and Offset&", Vector) = (1,1,0,0)
		_EmissionMap ("Glow &&", 2D) = "white" {}
		[HDR] _EmissionColor ("Emissive color", Vector) = (0,0,0,1)
		_MetallicGlossMap ("Metal Mask&&", 2D) = "white" {}
		_Metallic ("Metallic", Range(0, 1)) = 0
		[HDR] _MetalColor ("Color", Vector) = (1,1,1,1)
		[MaterialToggle] _UseGlossmap ("Use Glossmap (Metal Alpha)", Float) = 0
		_Glossiness ("Base Smoothness", Range(0, 1)) = 0.5
		_MetalGloss ("Metal Smoothness", Range(0, 1)) = 0
		_BumpMap ("Normal Map&&", 2D) = "bump" {}
		_BumpScale ("Normal strength", Range(0, 10)) = 1
		[MaterialToggle] _TwoSidedNormals ("Double-Sided", Float) = 0
		[Enum(Off,0,Back,2)] _Cull ("Culling", Float) = 2
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
		[MaterialToggle] _AddRain ("Add Rain", Float) = 0
		_WireIsMarble ("", Float) = 0
	}

	CGINCLUDE
	#include "WireBatch.cginc"

	float4 _MainTex_ST;
	float _Cutoff;
	float _Metallic;
	float4 _MetalColor;
	float4 _Color;
	ENDCG

	SubShader {
		Tags { "RenderType"="Opaque" "DisableBatching"="True" }
		LOD 200

		Pass {
			Name "DEFERRED"
			Tags { "LightMode"="Deferred" }
			Cull [_Cull]
			CGPROGRAM
			#pragma target 4.5
            #pragma multi_compile_local _ WIRE_MATERIAL_TABLE
            #pragma multi_compile_local _ WIRE_TEXTURE_ARRAYS
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float4 t0 : TEXCOORD1;
				float4 t1 : TEXCOORD2;
				float4 t2 : TEXCOORD3;
				float3 sh : TEXCOORD8;
				nointerpolation uint piece : TEXCOORD7;
			};

			v2f vert(appdata v)
			{
				v2f o;
				uint id = WirePiece(v.id);
				WirePieceInst p = _WireInst[id];

				float4 w4 = v.vertex.y * p.o2w[1];
				w4 = p.o2w[0] * v.vertex.x + w4;
				w4 = p.o2w[2] * v.vertex.z + w4;
				float4 wp = w4 + p.o2w[3];
				o.pos = mul(unity_MatrixVP, wp);
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				float3 worldPos = p.o2w[3].xyz * v.vertex.w + w4.xyz;

				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float3 wt = v.tangent.y * p.o2w[1].xyz;
				wt = p.o2w[0].xyz * v.tangent.x + wt;
				wt = p.o2w[2].xyz * v.tangent.z + wt;
				wt = normalize(wt);
				float sign = v.tangent.w * p.w2o[3].w;
				float3 wb = sign * cross(wn, wt);
				o.t0 = float4(wt.x, wb.x, wn.x, worldPos.x);
				o.t1 = float4(wt.y, wb.y, wn.y, worldPos.y);
				o.t2 = float4(wt.z, wb.z, wn.z, worldPos.z);
				// ambient, second order part per vertex (Unity's SHEvalLinearL2)
				float4 vB = wn.xyzz * wn.yzzx;
				o.sh = float3(dot(unity_SHBr, vB), dot(unity_SHBg, vB), dot(unity_SHBb, vB)) + unity_SHC.rgb * (wn.x * wn.x - wn.y * wn.y);
				o.piece = id;
				return o;
			}

			float3 _SkyAlphaPosition;
			float _BumpScale;
			float _Glossiness;
			float _MetalGloss;
			float _UseGlossmap;
			float _AddRain;
			float _TwoSidedNormals;
			float _Wet;
			float4 _EmissionColor;

			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _MetallicGlossMap; SamplerState sampler_MetallicGlossMap;
			// Valheim's globals (Creature has no property for them)
			Texture2D _NoiseTex; SamplerState sampler_NoiseTex;
			Texture2D _SkyAlphaTexture; SamplerState sampler_SkyAlphaTexture;
			Texture2D _EmissionMap; SamplerState sampler_EmissionMap;

			#ifdef WIRE_MATERIAL_TABLE
#define WIRE_AddRain (WireMaterial(i.piece, 7).y)
#define WIRE_BumpScale (WireMaterial(i.piece, 5).x)
#define WIRE_Color (WireMaterial(i.piece, 0))
#define WIRE_Cutoff (WireMaterial(i.piece, 6).z)
#define WIRE_EmissionColor (WireMaterial(i.piece, 1))
#define WIRE_Glossiness (WireMaterial(i.piece, 4).x)
#define WIRE_MetalColor (WireMaterial(i.piece, 2))
#define WIRE_Metallic (WireMaterial(i.piece, 4).y)
#define WIRE_MetalGloss (WireMaterial(i.piece, 4).w)
#define WIRE_TwoSidedNormals (WireMaterial(i.piece, 7).x)
#define WIRE_UseGlossmap (WireMaterial(i.piece, 7).w)
#else
#define WIRE_AddRain _AddRain
#define WIRE_BumpScale _BumpScale
#define WIRE_Color _Color
#define WIRE_Cutoff _Cutoff
#define WIRE_EmissionColor _EmissionColor
#define WIRE_Glossiness _Glossiness
#define WIRE_MetalColor _MetalColor
#define WIRE_Metallic _Metallic
#define WIRE_MetalGloss _MetalGloss
#define WIRE_TwoSidedNormals _TwoSidedNormals
#define WIRE_UseGlossmap _UseGlossmap
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MainTex; SamplerState sampler_WireArray_MainTex;
float4 WireSample_MainTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.Sample(sampler_WireArray_MainTex,float3(uv,WireMaterial(piece, 8).x)); else sampled = _MainTex.Sample(sampler_MainTex,uv); return sampled; }
#define WIRE_SAMPLE_MainTex(uv) WireSample_MainTex(i.piece,(uv))
Texture2DArray _WireArray_BumpMap; SamplerState sampler_WireArray_BumpMap;
float4 WireSample_BumpMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 2) != 0) sampled = _WireArray_BumpMap.Sample(sampler_WireArray_BumpMap,float3(uv,WireMaterial(piece, 8).y)); else sampled = _BumpMap.Sample(sampler_BumpMap,uv); return sampled; }
#define WIRE_SAMPLE_BumpMap(uv) WireSample_BumpMap(i.piece,(uv))
Texture2DArray _WireArray_EmissionMap; SamplerState sampler_WireArray_EmissionMap;
float4 WireSample_EmissionMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 16) != 0) sampled = _WireArray_EmissionMap.Sample(sampler_WireArray_EmissionMap,float3(uv,WireMaterial(piece, 9).x)); else sampled = _EmissionMap.Sample(sampler_EmissionMap,uv); return sampled; }
#define WIRE_SAMPLE_EmissionMap(uv) WireSample_EmissionMap(i.piece,(uv))
Texture2DArray _WireArray_MetallicGlossMap; SamplerState sampler_WireArray_MetallicGlossMap;
float4 WireSample_MetallicGlossMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 512) != 0) sampled = _WireArray_MetallicGlossMap.Sample(sampler_WireArray_MetallicGlossMap,float3(uv,WireMaterial(piece, 10).y)); else sampled = _MetallicGlossMap.Sample(sampler_MetallicGlossMap,uv); return sampled; }
#define WIRE_SAMPLE_MetallicGlossMap(uv) WireSample_MetallicGlossMap(i.piece,(uv))
#else
#define WIRE_SAMPLE_MainTex(uv) _MainTex.Sample(sampler_MainTex, (uv))
#define WIRE_SAMPLE_BumpMap(uv) _BumpMap.Sample(sampler_BumpMap, (uv))
#define WIRE_SAMPLE_EmissionMap(uv) _EmissionMap.Sample(sampler_EmissionMap, (uv))
#define WIRE_SAMPLE_MetallicGlossMap(uv) _MetallicGlossMap.Sample(sampler_MetallicGlossMap, (uv))
#endif
float _WireIsMarble;
void frag(v2f i, bool front : SV_IsFrontFace, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				float facing = front ? 1.0 : -1.0;
				float3 worldPos = float3(i.t0.w, i.t1.w, i.t2.w);
				float2 uv = i.uv;

				float4 nb = WIRE_SAMPLE_BumpMap(uv);
				float2 nxy = float2(nb.w * nb.x, nb.y) * 2 - 1;
				float3 n = float3(float2(nb.w * nb.x, nb.y) * 2, sqrt(1 - saturate(dot(nxy, nxy)))) + float3(-1, -1, -1);
				n = WIRE_BumpScale * n + float3(0, 0, 1);
				n.z = 0.5 < WIRE_TwoSidedNormals ? facing * n.z : n.z;

				float4 tex = WIRE_SAMPLE_MainTex(uv);
				float4 col = tex * WIRE_Color;
				float4 mm = WIRE_SAMPLE_MetallicGlossMap(uv);
				float metal = mm.x * WIRE_Metallic;
				float gm = mm.w * WIRE_Glossiness;
				col = metal * (col * WIRE_MetalColor - col) + col;
				float glossMapped = metal * (mm.x * WIRE_MetalGloss - gm) + gm;
				float plain = WIRE_Glossiness * dot(float3(1, 1, 1), tex.rgb) + WIRE_Glossiness;
				plain = metal * (WIRE_MetalGloss - plain) + plain;
				float smooth = 0.5 < WIRE_UseGlossmap ? glossMapped : plain;

				if (0.5 < WIRE_AddRain && i.t1.w < 2000)
				{
					float2 sn = (_NoiseTex.Sample(sampler_NoiseTex, worldPos.xz).xy - 0.5) * 0.003 + 0.5;
					sn = (worldPos.xz - _SkyAlphaPosition.xz) * 0.01 + sn;
					float sky = _SkyAlphaTexture.Sample(sampler_SkyAlphaTexture, sn).x;
					float dist = length(worldPos - _SkyAlphaPosition.xyz);
					float e = saturate((length(0.5 - sn) - 0.4) * 10.000001);
					float edge = 1 - (3 - 2 * e) * (e * e);
					float open = (dist - sky * 100) < 0.1 ? 1 : 1 - edge;
					outGBuffer1.w = (open * _Wet) * (0.8 - smooth) + smooth;
				}
				else outGBuffer1.w = smooth;

				float4 em = WIRE_SAMPLE_EmissionMap(uv);
				float3 glow = em.a * em.rgb;
				WireFadeClip(i.piece, i.pos.xy);
				clip(col.a - WIRE_Cutoff);
				float3 nw = normalize(float3(dot(i.t0.xyz, n), dot(i.t1.xyz, n), dot(i.t2.xyz, n)));
				outGBuffer1.xyz = metal * (col.rgb - 0.04) + 0.04;
				float3 diffuse = (-metal * 0.96 + 0.96) * col.rgb;
				float4 n4 = float4(nw, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer2 = float4(nw * 0.5 + 0.5, _WireIsMarble != 0 ? 1.0 / 3 : 1); // the reflections look for it
				outEmission = float4(glow * WIRE_EmissionColor.rgb + amb * diffuse, 1);
			}

#undef WIRE_AddRain
#undef WIRE_BumpScale
#undef WIRE_Color
#undef WIRE_Cutoff
#undef WIRE_EmissionColor
#undef WIRE_Glossiness
#undef WIRE_MetalColor
#undef WIRE_Metallic
#undef WIRE_MetalGloss
#undef WIRE_TwoSidedNormals
#undef WIRE_UseGlossmap
#undef WIRE_SAMPLE_MainTex
#undef WIRE_SAMPLE_BumpMap
#undef WIRE_SAMPLE_EmissionMap
#undef WIRE_SAMPLE_MetallicGlossMap
ENDCG
		}

		Pass {
			Name "ShadowCaster"
			Tags { "LightMode"="ShadowCaster" }
			Cull [_Cull]
			CGPROGRAM
			#pragma target 4.5
            #pragma multi_compile_local _ WIRE_MATERIAL_TABLE
            #pragma multi_compile_local _ WIRE_TEXTURE_ARRAYS
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_shadowcaster
			#pragma multi_compile _ WIRE_SUN_ALL WIRE_LIT_ALL
			#pragma require setrtarrayindexfromanyshader : WIRE_LIT_ALL

			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				nointerpolation uint piece : TEXCOORD5;
				WIRE_CAST_CUT
			};

			v2f vert(appdata v)
			{
				v2f o = (v2f)0;
				uint id = WireCastPiece(v.id);
				if (WireCastOff(id)) return o; // outside this sun cascade: nothing of it drawn there
				WirePieceInst p = _WireInst[id];
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float4 wp = v.vertex.y * p.o2w[1];
				wp = p.o2w[0] * v.vertex.x + wp;
				wp = p.o2w[2] * v.vertex.z + wp;
				wp = p.o2w[3] * v.vertex.w + wp;
				if (WIRE_CAST_BIAS.z != 0.0)
				{
					float3 l = normalize(_WorldSpaceLightPos0.xyz - wp.xyz * _WorldSpaceLightPos0.w);
					float sh = dot(wn, l);
					wp.xyz -= wn * (sqrt(1 - sh * sh) * WIRE_CAST_BIAS.z);
				}
				float4 c = WireCastClip(wp);
				float z = c.z;
				#if !defined(SHADOWS_CUBE_IN_DEPTH_TEX)
				z = max(min(WIRE_CAST_BIAS.x / c.w, 0), -1) + z;
				#endif
				c.z = lerp(z, min(c.w, z), WIRE_CAST_BIAS.y);
				WIRE_CAST_PLACE(o, c);
				o.piece = id;
				return o;
			}

			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _MetallicGlossMap; SamplerState sampler_MetallicGlossMap;

			#ifdef WIRE_MATERIAL_TABLE
#define WIRE_Color (WireMaterial(i.piece, 0))
#define WIRE_Cutoff (WireMaterial(i.piece, 6).z)
#define WIRE_MetalColor (WireMaterial(i.piece, 2))
#define WIRE_Metallic (WireMaterial(i.piece, 4).y)
#else
#define WIRE_Color _Color
#define WIRE_Cutoff _Cutoff
#define WIRE_MetalColor _MetalColor
#define WIRE_Metallic _Metallic
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MainTex; SamplerState sampler_WireArray_MainTex;
float4 WireSample_MainTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.Sample(sampler_WireArray_MainTex,float3(uv,WireMaterial(piece, 8).x)); else sampled = _MainTex.Sample(sampler_MainTex,uv); return sampled; }
#define WIRE_SAMPLE_MainTex(uv) WireSample_MainTex(i.piece,(uv))
Texture2DArray _WireArray_MetallicGlossMap; SamplerState sampler_WireArray_MetallicGlossMap;
float4 WireSample_MetallicGlossMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 512) != 0) sampled = _WireArray_MetallicGlossMap.Sample(sampler_WireArray_MetallicGlossMap,float3(uv,WireMaterial(piece, 10).y)); else sampled = _MetallicGlossMap.Sample(sampler_MetallicGlossMap,uv); return sampled; }
#define WIRE_SAMPLE_MetallicGlossMap(uv) WireSample_MetallicGlossMap(i.piece,(uv))
#else
#define WIRE_SAMPLE_MainTex(uv) _MainTex.Sample(sampler_MainTex, (uv))
#define WIRE_SAMPLE_MetallicGlossMap(uv) _MetallicGlossMap.Sample(sampler_MetallicGlossMap, (uv))
#endif
float4 frag(v2f i) : SV_Target
			{
				float a = WIRE_SAMPLE_MainTex(i.uv).a * WIRE_Color.a;
				float metal = WIRE_SAMPLE_MetallicGlossMap(i.uv).x * WIRE_Metallic;
				a = metal * (a * WIRE_MetalColor.a - a) + a;
				WireFadeClip(i.piece, i.pos.xy);
				clip(a - WIRE_Cutoff);
				return 0;
			}

#undef WIRE_Color
#undef WIRE_Cutoff
#undef WIRE_MetalColor
#undef WIRE_Metallic
#undef WIRE_SAMPLE_MainTex
#undef WIRE_SAMPLE_MetallicGlossMap
ENDCG
		}
	}
}
