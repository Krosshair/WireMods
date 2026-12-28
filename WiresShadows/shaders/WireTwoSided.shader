// Unity's Standard shader as Valheim uses it, opaque and cutout, and Valheim's "Standard TwoSided" (the
// same with both sides drawn): the deferred pass and the shadow caster, rewritten to read each piece's
// matrices from a buffer so pieces can be drawn with GPU-culled indirect draws. Written to follow the
// compiled programs op for op, so the result matches its pixels.
// The specular setup is _WireSpecular. What isn't here (and stays on Valheim's renderer, see
// Instancing.BatchShader): parallax, specular/gloss maps, blended modes, highlights or reflections
// switched off, detail maps on the second UVs.
Shader "Hidden/WireTwoSided" {
	Properties {
		_Color ("Color", Vector) = (1,1,1,1)
		_MainTex ("Albedo", 2D) = "white" {}
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
		_Glossiness ("Smoothness", Range(0, 1)) = 0.5
		[Gamma] _Metallic ("Metallic", Range(0, 1)) = 0
		_BumpScale ("Scale", Float) = 1
		_BumpMap ("Normal Map", 2D) = "bump" {}
		_OcclusionStrength ("Strength", Range(0, 1)) = 1
		_OcclusionMap ("Occlusion", 2D) = "white" {}
		_EmissionColor ("Color", Vector) = (0,0,0,1)
		_EmissionMap ("Emission", 2D) = "white" {}
		_MetallicGlossMap ("Metallic", 2D) = "white" {}
		_GlossMapScale ("Smoothness Scale", Range(0, 1)) = 1
		_WireOneSided ("Back faces left out", Float) = 0
		_WireSpecular ("Specular setup", Float) = 0
		_SpecColor ("Specular", Color) = (0.2,0.2,0.2,1)
		_DetailMask ("Detail Mask", 2D) = "white" {}
		_DetailAlbedoMap ("Detail Albedo x2", 2D) = "grey" {}
		_DetailNormalMapScale ("Scale", Float) = 1
		_DetailNormalMap ("Detail Normal Map", 2D) = "bump" {}
	}

	CGINCLUDE
	#include "WireBatch.cginc"
	float4 _MainTex_ST;
	float4 _Color;
	float _Cutoff;
	// what the cutout tests: with smoothness kept in the albedo's alpha, only the tint's
	float WireAlpha(float texAlpha)
	{
	#ifdef _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
		return _Color.a;
	#else
		return texAlpha * _Color.a;
	#endif
	}
	ENDCG

	SubShader {
		Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "DisableBatching"="True" }
		LOD 200

		Pass {
			Name "DEFERRED"
			Tags { "LightMode"="Deferred" }
			Cull Off
			CGPROGRAM
			#pragma target 4.5
			#pragma multi_compile_local _ _NORMALMAP
			#pragma multi_compile_local _ _EMISSION
			#pragma multi_compile_local _ _ALPHATEST_ON
			#pragma multi_compile_local _ _METALLICGLOSSMAP
			#pragma multi_compile_local _ _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
			#pragma multi_compile_local _ _DETAIL_MULX2
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float3 t0 : TEXCOORD1; // tangent, binormal, normal in world space
				float3 t1 : TEXCOORD2;
				float3 t2 : TEXCOORD3;
				float3 sh : TEXCOORD4;
				nointerpolation uint piece : TEXCOORD5;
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

				float3 wt = v.tangent.y * p.o2w[1].xyz;
				wt = p.o2w[0].xyz * v.tangent.x + wt;
				wt = p.o2w[2].xyz * v.tangent.z + wt;
				wt = normalize(wt);
				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float3 wb = (v.tangent.w * p.w2o[3].w) * cross(wn, wt);
				o.t0 = wt; o.t1 = wb; o.t2 = wn;
				// ambient, second order part per vertex (Unity's SHEvalLinearL2)
				float4 vB = wn.xyzz * wn.yzzx;
				o.sh = float3(dot(unity_SHBr, vB), dot(unity_SHBg, vB), dot(unity_SHBb, vB)) + unity_SHC.rgb * (wn.x * wn.x - wn.y * wn.y);
				o.piece = id;
				return o;
			}

			float _Metallic;
			float _Glossiness;
			float _BumpScale;
			float _OcclusionStrength;
			float4 _EmissionColor;
			float _GlossMapScale;
			float _WireOneSided;
			float _WireSpecular;
			float4 _SpecColor; // not declared by an include here
			float4 _DetailAlbedoMap_ST;
			float _DetailNormalMapScale;

			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _OcclusionMap; SamplerState sampler_OcclusionMap;
			Texture2D _EmissionMap; SamplerState sampler_EmissionMap;
			Texture2D _MetallicGlossMap; SamplerState sampler_MetallicGlossMap;
			Texture2D _DetailMask; SamplerState sampler_DetailMask;
			Texture2D _DetailAlbedoMap; SamplerState sampler_DetailAlbedoMap;
			Texture2D _DetailNormalMap; SamplerState sampler_DetailNormalMap;

			void frag(v2f i, bool front : SV_IsFrontFace, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				float4 tex = _MainTex.Sample(sampler_MainTex, i.uv);
				// the mesh winding, as Unity culls it: a mirrored part draws it flipped
				if (_WireOneSided > 0.5 && front == (_WireInst[i.piece].w2o[3].w < 0)) discard;
				WireFadeClip(i.piece, i.pos.xy);
				#ifdef _ALPHATEST_ON
				clip(WireAlpha(tex.a) - _Cutoff);
				#endif
				float metallic, smoothness;
				#ifdef _METALLICGLOSSMAP
				float4 mg = _MetallicGlossMap.Sample(sampler_MetallicGlossMap, i.uv);
				metallic = mg.r;
				#ifdef _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
				smoothness = tex.a * _GlossMapScale;
				#else
				smoothness = mg.a * _GlossMapScale;
				#endif
				#else
				metallic = _Metallic;
				#ifdef _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
				smoothness = tex.a * _GlossMapScale;
				#else
				smoothness = _Glossiness;
				#endif
				#endif
				float3 albedo = tex.rgb * _Color.rgb;
				#ifdef _DETAIL_MULX2
				// the same UVs as the main maps, with the detail map's own tiling
				float2 uv0 = (i.uv - _MainTex_ST.zw) / _MainTex_ST.xy;
				float2 detailUv = uv0 * _DetailAlbedoMap_ST.xy + _DetailAlbedoMap_ST.zw;
				float detailMask = _DetailMask.Sample(sampler_DetailMask, i.uv).a;
				albedo *= lerp(1, _DetailAlbedoMap.Sample(sampler_DetailAlbedoMap, detailUv).rgb * 4.59479380, detailMask);
				#endif
				float3 specular = metallic * (albedo - 0.04) + 0.04;
				float3 diffuse = (-metallic * 0.96 + 0.96) * albedo;
				if (_WireSpecular > 0.5)
				{
					specular = _SpecColor.rgb;
					diffuse = albedo * (1 - max(max(specular.r, specular.g), specular.b));
				}
				float occlusion = _OcclusionMap.Sample(sampler_OcclusionMap, i.uv).g * _OcclusionStrength + (1.0 - _OcclusionStrength);

				float3 n;
				#ifdef _NORMALMAP
				float4 nm = _BumpMap.Sample(sampler_BumpMap, i.uv);
				float2 nxy = float2(nm.w * nm.x, nm.y) * 2 - 1;
				nxy = nxy * _BumpScale;
				float nz = sqrt(1 - min(dot(nxy, nxy), 1));
				#ifdef _DETAIL_MULX2
				float4 dm = _DetailNormalMap.Sample(sampler_DetailNormalMap, detailUv);
				float2 dxy = (float2(dm.w * dm.x, dm.y) * 2 - 1) * _DetailNormalMapScale;
				float3 blended = normalize(float3(nxy + dxy, nz * sqrt(1 - min(dot(dxy, dxy), 1))));
				float3 tn = lerp(float3(nxy, nz), blended, detailMask);
				nxy = tn.xy; nz = tn.z;
				#endif
				n = i.t2 * nz + (i.t0 * nxy.x + i.t1 * nxy.y);
				#else
				n = i.t2;
				#endif
				n = normalize(n);

				float4 n4 = float4(n, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				float3 emission = diffuse * (occlusion * amb);
				#ifdef _EMISSION
				emission = emission + _EmissionMap.Sample(sampler_EmissionMap, i.uv).rgb * _EmissionColor.rgb;
				#endif

				outGBuffer0 = float4(diffuse, occlusion);
				outGBuffer1 = float4(specular, smoothness);
				outGBuffer2 = float4(n * 0.5 + 0.5, 1);
				outEmission = float4(emission, 1);
			}
			ENDCG
		}

		Pass {
			Name "ShadowCaster"
			Tags { "LightMode"="ShadowCaster" }
			Cull Off // Valheim culls back faces here; done in the fragment so a mirrored part culls its own back
			CGPROGRAM
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_shadowcaster
			#pragma multi_compile _ WIRE_SUN_ALL WIRE_LIT_ALL
			#pragma require setrtarrayindexfromanyshader : WIRE_LIT_ALL
			#pragma multi_compile_local _ _ALPHATEST_ON
			#pragma multi_compile_local _ _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A

			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				nointerpolation uint piece : TEXCOORD1;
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

			float4 frag(v2f i, bool front : SV_IsFrontFace) : SV_Target
			{
				// the mesh winding, as Unity culls it: a mirrored part draws it flipped
				if (front == (_WireInst[i.piece].w2o[3].w < 0)) discard;
				float a = WireAlpha(_MainTex.Sample(sampler_MainTex, i.uv).a);
				WireFadeClip(i.piece, i.pos.xy);
				#ifdef _ALPHATEST_ON
				clip(a - _Cutoff);
				#endif
				return 0;
			}
			ENDCG
		}
	}
}
