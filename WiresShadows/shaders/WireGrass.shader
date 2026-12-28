// Valheim's Custom/Grass (deferred + shadow caster), rewritten to read each part's matrices from a buffer so
// planted barley, flax and the grass on turf roofs can be drawn with GPU-culled indirect draws.
// Written to follow Valheim's compiled programs op for op (wind, the player pushing through, cutout,
// two-sided normals), so the result matches its pixels.
Shader "Hidden/WireGrass" {
	Properties {
		_Color ("Color", Color) = (1,1,1,1)
		_MainTex ("Albedo (RGB)", 2D) = "white" {}
		_TerrainColorTex ("Terrain color (RGB)", 2D) = "white" {}
		_TerrainColorScale ("Terrain color scale", Float) = 0.01
		_BumpMap ("Normal Map", 2D) = "bump" {}
		_BumpScale ("Normal scale", Float) = 1
		_NormalHack ("Normal hack", Float) = 0
		[MaterialToggle] _TwoSidedNormals ("Twosided normals", Float) = 0
		_EmissiveTex ("Emissive (RGB)", 2D) = "white" {}
		[HDR] _EmissionColor ("Emissive", Color) = (0,0,0,0)
		_Glossiness ("Smoothness", Range(0, 1)) = 0.5
		_Metallic ("Metallic", Range(0, 1)) = 0
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
		_Height ("Height", Float) = 15
		_SwaySpeed ("SwaySpeed", Float) = 15
		_SwayDistance ("SwayDistance", Float) = 0.5
		_PushDistance ("Push distance", Float) = 0.5
		[MaterialToggle] _CamCull ("Near camera cull", Float) = 1
	}

	CGINCLUDE
	#include "WireBatch.cginc"

	float _Height;
	float _SwaySpeed;
	float _SwayDistance;
	float _PushDistance;
	float3 _PlayerPosition;    // Valheim's globals (ClutterSystem)
	float3 _PlayerOldPosition;
	float4 _GlobalWind1;       // Valheim's globals (EnvMan)
	float4 _GlobalWind2;
	float _GlobalWindAlpha;

	// one wind's gusts and lean at a world position, by height up the blade
	float3 WireGrassWind(float3 wp, float h, float4 wind)
	{
		float across = wind.x * wp.z - wind.z * wp.x;
		float along = wind.x * wp.x + wind.z * wp.z;
		float3 phase = float3(across * -0.3, across * -0.432, along * -0.2);
		float s = wind.w * 0.5 + 0.5;
		float t = _SwaySpeed * _Time.x;
		float3 a = sin(t * s + phase.z) * wind.xyz;
		float3 q = sin(t * float3(0.3412, -1.0412, 1.33457) * s + phase);
		a = q.z * a;
		float strength = abs(q.x * q.y + q.x * q.y) * 0.75 + 0.25;
		float3 gust = a * _SwayDistance * h * wind.w * strength;
		float3 lean = _SwayDistance * wind.xyz * h * wind.w * 0.4;
		float3 d = gust * 0.5 + lean;
		return float3(d.x, d.y - length(d.xz) * 0.5, d.z);
	}

	// Valheim's vertex: wind, then the player pushing through. Returns object space.
	float4 WireGrassVertex(WirePieceInst p, float4 v)
	{
		float4 w = v.y * p.o2w[1];
		w = p.o2w[0] * v.x + w;
		w = p.o2w[2] * v.z + w;
		w = p.o2w[3] * v.w + w;
		float h = saturate(v.y / _Height);
		float3 d1 = WireGrassWind(w.xyz, h, _GlobalWind1);
		float3 d2 = WireGrassWind(w.xyz, h, _GlobalWind2);
		float3 pos = _GlobalWindAlpha * (d2 - d1) + d1 + w.xyz;

		// how far from the player's path between this frame and the last, on the ground
		float2 dir = normalize(_PlayerOldPosition.xz - _PlayerPosition.xz);
		float2 side = normalize(float2(dir.y, -dir.x));
		float2 from = pos.xz - _PlayerPosition.xz;
		float along = dot(dir, from);
		float perp = dot(side, from);
		float seg = length(_PlayerPosition.xz - _PlayerOldPosition.xz);
		float dOld = length(_PlayerOldPosition.xz - pos.xz);
		float dCur = length(_PlayerPosition.xz - pos.xz);
		bool before = seg < 0.01 || along < 0;
		float dist = seg < along ? dOld : abs(perp);
		dist = before ? dCur : dist;
		float f = (1 - min(dist, 1)) * h;
		float2 away2 = p.o2w[3].xz - _PlayerPosition.xz;
		float3 away = float3(away2.x, 0, away2.y) * rsqrt(dot(away2, away2));
		float3 bent = f * away * _PushDistance + pos;
		float bentY = bent.y - f * _PushDistance;
		if (_PlayerPosition.y < pos.y) pos = float3(bent.x, bentY, bent.z);

		float4 back = pos.y * p.w2o[1];
		back = p.w2o[0] * pos.x + back;
		back = p.w2o[2] * pos.z + back;
		back = p.w2o[3] * w.w + back;
		return normalize(back) * length(v);
	}
	ENDCG

	SubShader {
		Tags { "RenderType"="Opaque" "DisableBatching"="True" }
		LOD 200

		Pass {
			Name "DEFERRED"
			Tags { "LightMode"="Deferred" }
			Cull Off
			CGPROGRAM
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt

			float4 _MainTex_ST;

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float4 t0 : TEXCOORD1;
				float4 t1 : TEXCOORD2;
				float4 t2 : TEXCOORD3;
				float3 viewPos : TEXCOORD4;
				float3 sh : TEXCOORD5;
				nointerpolation uint piece : TEXCOORD6;
			};

			v2f vert(appdata v)
			{
				v2f o;
				uint id = WirePiece(v.id);
				WirePieceInst p = _WireInst[id];
				float4 op = WireGrassVertex(p, v.vertex);

				float4 w3 = op.y * p.o2w[1];
				w3 = p.o2w[0] * op.x + w3;
				w3 = p.o2w[2] * op.z + w3;
				float4 w4 = w3 + p.o2w[3];
				o.viewPos = mul(unity_MatrixV, w4).xyz;
				o.pos = mul(unity_MatrixVP, w4);
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				float3 worldPos = p.o2w[3].xyz * op.w + w3.xyz;

				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float3 wt = v.tangent.y * p.o2w[1].xyz;
				wt = p.o2w[0].xyz * v.tangent.x + wt;
				wt = p.o2w[2].xyz * v.tangent.z + wt;
				wt = normalize(wt);
				float3 wb = (v.tangent.w * p.w2o[3].w) * cross(wn, wt);
				o.t0 = float4(wt.x, wb.x, wn.x, worldPos.x);
				o.t1 = float4(wt.y, wb.y, wn.y, worldPos.y);
				o.t2 = float4(wt.z, wb.z, wn.z, worldPos.z);
				float4 vB = wn.xyzz * wn.yzzx;
				o.sh = float3(dot(unity_SHBr, vB), dot(unity_SHBg, vB), dot(unity_SHBb, vB)) + unity_SHC.rgb * (wn.x * wn.x - wn.y * wn.y);
				o.piece = id;
				return o;
			}

			float _TerrainColorScale;
			float _BumpScale;
			float _NormalHack;
			float _CamCull;
			float _TwoSidedNormals;
			float _Glossiness;
			float _Metallic;
			float4 _Color;
			float4 _EmissionColor;
			float _Cutoff;

			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _TerrainColorTex; SamplerState sampler_TerrainColorTex;
			Texture2D _EmissiveTex; SamplerState sampler_EmissiveTex;

			void frag(v2f i, bool front : SV_IsFrontFace, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				WireFadeClip(i.piece, i.pos.xy);
				if (0.5 < _CamCull && length(i.viewPos) < 2) discard;

				float4 bm = _BumpMap.Sample(sampler_BumpMap, i.uv);
				bm.x = bm.w * bm.x;
				float3 nr;
				nr.xy = bm.xy + bm.xy;
				float2 nt = bm.xy * 2 - 1;
				nr.z = sqrt(1 - min(dot(nt, nt), 1));
				float3 n = _BumpScale * (nr - 1) + float3(0, 0, 1);
				n = _NormalHack * (1 - n) + n;
				if (0.5 < _TwoSidedNormals) n.z = front ? n.z : -n.z;

				float4 tex = _MainTex.Sample(sampler_MainTex, i.uv);
				float3 col = tex.rgb * _Color.rgb;
				float3 terrain = _TerrainColorTex.Sample(sampler_TerrainColorTex, float2(i.t0.w, i.t2.w) * _TerrainColorScale).rgb;
				col *= terrain;
				float4 em = _EmissiveTex.Sample(sampler_EmissiveTex, i.uv);
				clip(tex.a * _Color.a - _Cutoff);

				float3 nw = normalize(float3(dot(i.t0.xyz, n), dot(i.t1.xyz, n), dot(i.t2.xyz, n)));
				float4 n4 = float4(nw, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				float3 diffuse = (-_Metallic * 0.96 + 0.96) * col;
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer1 = float4(_Metallic * (col - 0.04) + 0.04, _Glossiness);
				outGBuffer2 = float4(nw * 0.5 + 0.5, 1);
				outEmission = float4(em.a * em.rgb * _EmissionColor.rgb + amb * diffuse, 1);
			}
			ENDCG
		}

		Pass {
			Name "ShadowCaster"
			Tags { "LightMode"="ShadowCaster" }
			Cull Off
			CGPROGRAM
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_shadowcaster
			#pragma multi_compile _ WIRE_SUN_ALL WIRE_LIT_ALL
			#pragma require setrtarrayindexfromanyshader : WIRE_LIT_ALL

			float4 _MainTex_ST;
			float4 _Color;
			float _Cutoff;
			Texture2D _MainTex; SamplerState sampler_MainTex;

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
				float4 op = WireGrassVertex(p, v.vertex);
				float4 wp = op.y * p.o2w[1];
				wp = p.o2w[0] * op.x + wp;
				wp = p.o2w[2] * op.z + wp;
				wp = p.o2w[3] * op.w + wp;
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
				clip(_MainTex.Sample(sampler_MainTex, i.uv).a * _Color.a - _Cutoff);
				return 0;
			}
			ENDCG
		}
	}
}
