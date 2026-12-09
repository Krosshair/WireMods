// Valheim's Standard TwoSided (Unity's Standard shader with both sides drawn): the deferred pass and
// the shadow caster, for the cutout look it is used with (alpha test, optional normal map and emission),
// rewritten to read each piece's matrices from a buffer so pieces can be drawn with GPU-culled indirect
// draws. Written to follow the compiled programs op for op, so the result matches its pixels.
// What isn't here (and stays on Valheim's renderer, see Instancing.BatchShader): metallic/gloss map,
// parallax, detail maps, smoothness from the albedo alpha, blended modes.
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
	}

	CGINCLUDE
	#include "WireBatch.cginc"
	float4 _MainTex_ST;
	float4 _Color;
	float _Cutoff;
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

			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _OcclusionMap; SamplerState sampler_OcclusionMap;
			Texture2D _EmissionMap; SamplerState sampler_EmissionMap;

			void frag(v2f i, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				float4 tex = _MainTex.Sample(sampler_MainTex, i.uv);
				WireFadeClip(i.piece, i.pos.xy);
				clip(tex.a * _Color.a - _Cutoff);
				float3 albedo = tex.rgb * _Color.rgb;
				float3 specular = _Metallic * (albedo - 0.04) + 0.04;
				float3 diffuse = (-_Metallic * 0.96 + 0.96) * albedo;
				float occlusion = _OcclusionMap.Sample(sampler_OcclusionMap, i.uv).g * _OcclusionStrength + (1.0 - _OcclusionStrength);

				float3 n;
				#ifdef _NORMALMAP
				float4 nm = _BumpMap.Sample(sampler_BumpMap, i.uv);
				float2 nxy = float2(nm.w * nm.x, nm.y) * 2 - 1;
				nxy = nxy * _BumpScale;
				float nz = sqrt(1 - min(dot(nxy, nxy), 1));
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
				outGBuffer1 = float4(specular, _Glossiness);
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

			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				nointerpolation uint piece : TEXCOORD1;
			};

			v2f vert(appdata v)
			{
				v2f o = (v2f)0;
				uint id = WirePiece(v.id);
				if (WireOffCascade(id)) return o; // outside this sun cascade: nothing of it drawn there
				WirePieceInst p = _WireInst[id];
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float4 wp = v.vertex.y * p.o2w[1];
				wp = p.o2w[0] * v.vertex.x + wp;
				wp = p.o2w[2] * v.vertex.z + wp;
				wp = p.o2w[3] * v.vertex.w + wp;
				if (unity_LightShadowBias.z != 0.0)
				{
					float3 l = normalize(_WorldSpaceLightPos0.xyz - wp.xyz * _WorldSpaceLightPos0.w);
					float sh = dot(wn, l);
					wp.xyz -= wn * (sqrt(1 - sh * sh) * unity_LightShadowBias.z);
				}
				float4 c = mul(unity_MatrixVP, wp);
				float z = c.z;
				#if !defined(SHADOWS_CUBE_IN_DEPTH_TEX)
				z = max(min(unity_LightShadowBias.x / c.w, 0), -1) + z;
				#endif
				c.z = lerp(z, min(c.w, z), unity_LightShadowBias.y);
				o.pos = c;
				o.piece = id;
				return o;
			}

			Texture2D _MainTex; SamplerState sampler_MainTex;

			float4 frag(v2f i, bool front : SV_IsFrontFace) : SV_Target
			{
				// the mesh winding, as Unity culls it: a mirrored part draws it flipped
				if (front == (_WireInst[i.piece].w2o[3].w < 0)) discard;
				float a = _MainTex.Sample(sampler_MainTex, i.uv).a * _Color.a;
				WireFadeClip(i.piece, i.pos.xy);
				clip(a - _Cutoff);
				return 0;
			}
			ENDCG
		}
	}
}
