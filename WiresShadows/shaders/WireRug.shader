// Valheim's Custom/Rug (deferred pass only), rewritten to read each rug's matrices from a buffer so
// rugs and carpets can be drawn with GPU-culled indirect draws, as WirePiece does for pieces.
// Written to follow Valheim's compiled deferred program op for op (HDR variant, no light probe
// volume: Valheim has none), so the result matches its pixels.
// Valheim's shader has no shadow caster pass and no LOD crossfade variant, so neither has this one:
// a rug casts nothing into Unity's maps and pops between LODs as before. The ZFade properties are
// in its property list but nothing reads them.
Shader "Hidden/WireRug" {
	Properties {
		_Color ("Color", Vector) = (1,1,1,1)
		_MainTex ("Albedo (RGB)", 2D) = "white" {}
		_Glossiness ("Smoothness", Range(0, 1)) = 0.5
		_Metallic ("Metallic", Range(0, 1)) = 0
		_BumpMap ("Normal Map", 2D) = "bump" {}
		_BumpScale ("Normal intensity", Float) = 1
		_EmissionColor ("Emissive", Vector) = (0,0,0,0)
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
		[Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
	}

	SubShader {
		Tags { "RenderType"="Opaque" "Queue"="Geometry+200" "DisableBatching"="True" }
		LOD 200

		Pass {
			Name "DEFERRED"
			Tags { "LightMode"="Deferred" }
			ZWrite [_ZWrite]
			Cull Off // Valheim draws both sides of a rug (found by the parity test: the folded edges of the Bjorn rug)
			CGPROGRAM
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt
			#include "WireBatch.cginc"

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; float4 color : COLOR; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float4 t0 : TEXCOORD1;
				float4 t1 : TEXCOORD2;
				float4 t2 : TEXCOORD3;
				float4 color : TEXCOORD4;
				float3 sh : TEXCOORD5;
			};

			float4 _MainTex_ST;
			float4 _Color;
			float4 _EmissionColor;
			float _Glossiness;
			float _Metallic;
			float _BumpScale;
			float _Cutoff;
			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _MainTex; SamplerState sampler_MainTex;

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
				o.color = v.color;
				return o;
			}

			void frag(v2f i, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				float3 pk = _BumpMap.Sample(sampler_BumpMap, i.uv).xyw;
				float2 nxy = float2(pk.z * pk.x, pk.y) * 2 - 1;
				float3 n = float3(float2(pk.z * pk.x, pk.y) * 2, sqrt(1 - saturate(dot(nxy, nxy)))) + float3(-1, -1, -1);
				n = _BumpScale * n + float3(0, 0, 1);

				float4 col = _MainTex.Sample(sampler_MainTex, i.uv) * _Color;
				col = col * i.color;
				clip(col.a - _Cutoff);
				float3 nw = normalize(float3(dot(i.t0.xyz, n), dot(i.t1.xyz, n), dot(i.t2.xyz, n)));
				outGBuffer1.xyz = _Metallic * (col.rgb - 0.04) + 0.04;
				outGBuffer1.w = _Glossiness;
				float3 diffuse = (-_Metallic * 0.96 + 0.96) * col.rgb;
				float4 n4 = float4(nw, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer2 = float4(nw * 0.5 + 0.5, 2.0 / 3); // a built surface: GI lights it by its shape (WireSkyApply)
				outEmission = float4(diffuse * amb + _EmissionColor.rgb, 1);
			}
			ENDCG
		}
	}
}
