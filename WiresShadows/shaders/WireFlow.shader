// Valheim's Custom/FlowOpaque (deferred + shadow caster), rewritten to read each part's matrices from a buffer
// so the flowing liquid on black forges, artisan tables and wisp fountains can be drawn with GPU-culled
// indirect draws. Written to follow Valheim's compiled programs op for op.
Shader "Hidden/WireFlow" {
	Properties {
		_Color ("Color", Color) = (1,1,1,1)
		_MainTex ("Albedo (RGB)", 2D) = "white" {}
		_FoamTex ("Foam", 2D) = "white" {}
		_FoamColor ("Foam Color", Color) = (1,1,1,1)
		_Glossiness ("Smoothness", Range(0, 1)) = 0.5
		_Metallic ("Metallic", Range(0, 1)) = 0
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
		_SpeedX ("Speed X", Float) = 1
		_SpeedY ("Speed Y", Float) = 1
		_FoamSpeed ("Foam Speed", Float) = 1
		_BumpMap ("Normal Map", 2D) = "bump" {}
		_BumpScale ("Normal scale", Float) = 1
		_EmissionMap ("Emissive (RGB)", 2D) = "white" {}
		[HDR] _EmissionColor ("Emissive color", Color) = (0,0,0,1)
		[Enum(Off,0,Back,2)] _Cull ("Cull", Float) = 2
	}

	CGINCLUDE
	#include "WireBatch.cginc"

	float4 _MainTex_ST;
	float4 _Color;
	float4 _FoamColor;
	float _SpeedX;
	float _SpeedY;
	float _FoamSpeed;
	float _Cutoff;
	Texture2D _MainTex; SamplerState sampler_MainTex;
	Texture2D _FoamTex; SamplerState sampler_FoamTex;

	// the surface colour: the texture, with the drifting foam mixed in
	float4 WireFlowColor(float2 uv)
	{
		float2 foamUv = (float2(_SpeedX, _SpeedY) * _Time.x * _FoamSpeed + uv) * 4;
		float foam = _FoamTex.Sample(sampler_FoamTex, foamUv).x;
		float4 c = _MainTex.Sample(sampler_MainTex, uv) * _Color;
		return foam * (_FoamColor - c) + c;
	}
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
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt

			float4 _BumpMap_ST;

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float4 uv : TEXCOORD0; // main texture's, normal map's
				float3 t0 : TEXCOORD1;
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
				float4 w3 = v.vertex.y * p.o2w[1];
				w3 = p.o2w[0] * v.vertex.x + w3;
				w3 = p.o2w[2] * v.vertex.z + w3;
				o.pos = mul(unity_MatrixVP, w3 + p.o2w[3]);
				o.uv.xy = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				o.uv.zw = v.uv * _BumpMap_ST.xy + _BumpMap_ST.zw;

				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float3 wt = v.tangent.y * p.o2w[1].xyz;
				wt = p.o2w[0].xyz * v.tangent.x + wt;
				wt = p.o2w[2].xyz * v.tangent.z + wt;
				wt = normalize(wt);
				float3 wb = (v.tangent.w * p.w2o[3].w) * cross(wn, wt);
				o.t0 = float3(wt.x, wb.x, wn.x);
				o.t1 = float3(wt.y, wb.y, wn.y);
				o.t2 = float3(wt.z, wb.z, wn.z);
				float4 vB = wn.xyzz * wn.yzzx;
				o.sh = float3(dot(unity_SHBr, vB), dot(unity_SHBg, vB), dot(unity_SHBb, vB)) + unity_SHC.rgb * (wn.x * wn.x - wn.y * wn.y);
				o.piece = id;
				return o;
			}

			float _BumpScale;
			float _Glossiness;
			float _Metallic;
			float4 _EmissionColor;
			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _EmissionMap; SamplerState sampler_EmissionMap;

			void frag(v2f i, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				WireFadeClip(i.piece, i.pos.xy);
				float4 col = WireFlowColor(i.uv.xy);
				float4 bm = _BumpMap.Sample(sampler_BumpMap, float2(_SpeedX, _SpeedY) * _Time.x + i.uv.zw);
				bm.x = bm.w * bm.x;
				float3 nr;
				nr.xy = bm.xy + bm.xy;
				float2 nt = bm.xy * 2 - 1;
				nr.z = sqrt(1 - min(dot(nt, nt), 1));
				float3 n = _BumpScale * (nr - 1) + float3(0, 0, 1);
				float4 em = _EmissionMap.Sample(sampler_EmissionMap, i.uv.xy);
				clip(col.a - _Cutoff);

				float3 nw = normalize(float3(dot(i.t0, n), dot(i.t1, n), dot(i.t2, n)));
				float4 n4 = float4(nw, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				float3 diffuse = (-_Metallic * 0.96 + 0.96) * col.rgb;
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer1 = float4(_Metallic * (col.rgb - 0.04) + 0.04, _Glossiness);
				outGBuffer2 = float4(nw * 0.5 + 0.5, 1);
				outEmission = float4(em.a * em.rgb * _EmissionColor.rgb + amb * diffuse, 1);
			}
			ENDCG
		}

		Pass {
			Name "ShadowCaster"
			Tags { "LightMode"="ShadowCaster" }
			Cull [_Cull]
			CGPROGRAM
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_shadowcaster
			#pragma multi_compile _ WIRE_SUN_ALL WIRE_LIT_ALL
			#pragma require setrtarrayindexfromanyshader : WIRE_LIT_ALL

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
				float4 wp = v.vertex.y * p.o2w[1];
				wp = p.o2w[0] * v.vertex.x + wp;
				wp = p.o2w[2] * v.vertex.z + wp;
				wp = p.o2w[3] * v.vertex.w + wp;
				if (WIRE_CAST_BIAS.z != 0.0)
				{
					float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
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
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				o.piece = id;
				return o;
			}

			float4 frag(v2f i) : SV_Target
			{
				WireFadeClip(i.piece, i.pos.xy);
				clip(WireFlowColor(i.uv).a - _Cutoff);
				return 0;
			}
			ENDCG
		}
	}
}
