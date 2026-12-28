// Valheim's Custom/Vegetation (deferred + shadow caster), rewritten to read each part's matrices from a
// buffer so trees and bushes can be drawn with GPU-culled indirect draws, as WirePiece does for pieces.
// Written to follow Valheim's compiled programs op for op (wind, ripple, the player pushing through,
// cutout, two-sided leaves), so the result matches its pixels.
// Left out: the metal map (_USEMETALMAP_ON, that material stays Valheim's) and light probe proxy
// volumes (Valheim has none).
Shader "Hidden/WireVegetation" {
	Properties {
        [HideInInspector] _WireTextureMask ("", Integer) = 0
        [HideInInspector] _WireArray_MainTex ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_BumpMap ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_MetallicTex ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_NoiseTex ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_EmissionMap ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_MetalTex ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_GlossMap ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_MossTex ("", 2DArray) = "" {}
        [HideInInspector] _WireArray_EmissiveTex ("", 2DArray) = "" {}

		_MainTex ("Albedo (RGB)", 2D) = "white" {}
		_Color ("Color", Vector) = (1,1,1,1)
		_Glossiness ("Smoothness", Range(0, 1)) = 0.5
		_Metallic ("Metallic", Range(0, 1)) = 0
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
		_BumpMap ("Normal Map", 2D) = "bump" {}
		_BumpScale ("Normal scale", Float) = 1
		[MaterialToggle] _TwoSidedNormals ("Twosided normals", Float) = 0
		_SphereNormals ("Spherical Normal", Range(0, 1)) = 0
		_SphereOffset ("Spherical offset", Float) = 0
		_EmissiveTex ("Emissive (RGB)", 2D) = "white" {}
		[HDR] _EmissionColor ("Emissive", Vector) = (0,0,0,0)
		_MossTex ("Moss (RGB)", 2D) = "white" {}
		_MossAlpha ("Moss alpha", Range(0, 1)) = 0
		_MossBlend ("Moss texture blend", Range(0, 10)) = 0
		_MossNormal ("MossNormal", Range(0, 1)) = 0.5
		_MossTransition ("MossTransition", Float) = 0.1
		[MaterialToggle] _AddSnow ("Add Snow", Float) = 1
		[MaterialToggle] _SnowSparkleLum ("Snow Sparkle via Luminosity", Float) = 0
		[MaterialToggle] _AddRain ("Add Rain", Float) = 1
		[MaterialToggle] _UV2Height ("Use UV2 as Height", Float) = 0
		_Height ("Height", Float) = 15
		_SwaySpeed ("SwaySpeed", Float) = 15
		_SwayDistance ("SwayDistance", Float) = 0.5
		_RippleSpeed ("Ripple speed", Float) = 100
		_RippleDistance ("Ripple distance", Float) = 0.5
		_RippleDeadzoneMin ("Ripple deadzone min", Range(0, 10)) = 0.3
		_RippleDeadzoneMax ("Ripple deadzone max", Range(0, 10)) = 2
		_PushDistance ("Push distance", Float) = 0
		[MaterialToggle] _PushClothMode ("Push cloth mode", Float) = 0
		[MaterialToggle] _CamCull ("Near camera cull", Float) = 1
		[Enum(Off,0,Back,2)] _Cull ("Cull", Float) = 0
	}

	CGINCLUDE
	#include "WireBatch.cginc"

	float _Height;
	float _SwaySpeed;
	float _SwayDistance;
	float _RippleSpeed;
	float _RippleDistance;
	float _RippleDeadzoneMin;
	float _RippleDeadzoneMax;
	float _PushDistance;
	float3 _PlayerPosition;    // Valheim's globals (ClutterSystem)
	float3 _PlayerOldPosition;
	float _UV2Height;
	float _SphereNormals;
	float _SphereOffset;
	float _PushClothMode;
	float4 _GlobalWind1;       // Valheim's globals (EnvMan)
	float4 _GlobalWind2;
	float _GlobalWindAlpha;

	// One wind's sway (along the wind, by height) and ripple (leaf flutter, past the dead zone), in object space.
	void WireVegWind(WirePieceInst p, float3 v, float h, float h2, float dz, float4 wind, out float3 sway, out float3 ripple)
	{
		float3 wd = wind.y * p.w2o[1].xyz;
		wd = p.w2o[0].xyz * wind.x + wd;
		wd = p.w2o[2].xyz * wind.z + wd;
		float s = wind.w * 0.5 + 0.5;
		float2 sp = s * float2(_SwaySpeed, _RippleSpeed);
		float2 t = sp * _Time.x;
		float3 a = sin(_Time.x * sp.x + p.o2w[3].x) * wd;
		a = sin(t.x * 0.61234 + p.o2w[3].z) * a;
		a = a * _SwayDistance;
		a = h2 * a;
		float3 b = wd * _SwayDistance;
		b = h2 * b;
		b = b * wind.w;
		b = b * 0.5;
		sway = a * wind.w + b;

		float2 v10 = v.xz * 10;
		float3 q = _Time.x * sp.y + v10.xyy;
		q = v.yxy * 10 + q;
		q = sin(q);
		float c = t.y * 0.61234 + v10.x;
		c = v.y * 10 + c;
		c = sin(c);
		float2 r = c * q.xz;
		r = r * _RippleDistance;
		float ry = q.y * _RippleDistance;
		float3 d = dz * float3(r.x, ry, r.y);
		d = d * wind.w;
		d = d * float3(0.1, 0.05, 0.1);
		ripple = _UV2Height != 0 ? h * d : d;
	}

	// Valheim's vertex: wind, then the player pushing through (or a cloth pushed aside). Object space.
	float4 WireVegVertex(WirePieceInst p, float4 v, float uv2y, out float3 wpOut)
	{
		float h = _UV2Height != 0 ? saturate(uv2y) : saturate(v.y / _Height);
		float h2 = h * h;
		float dz = saturate((length(v.xz) - _RippleDeadzoneMin) / (_RippleDeadzoneMax - _RippleDeadzoneMin));
		float3 sway1, rip1, sway2, rip2;
		WireVegWind(p, v.xyz, h, h2, dz, _GlobalWind1, sway1, rip1);
		WireVegWind(p, v.xyz, h, h2, dz, _GlobalWind2, sway2, rip2);
		float3 sway = _GlobalWindAlpha * (sway2 - sway1) + sway1;
		float3 rip = _GlobalWindAlpha * (rip2 - rip1) + rip1;
		float len = length(v.xyz);
		float3 o = normalize(sway + v.xyz);
		o = o * len + rip;

		float4 w = o.y * p.o2w[1];
		w = p.o2w[0] * o.x + w;
		w = p.o2w[2] * o.z + w;
		w = p.o2w[3] * v.w + w;
		bool cloth = 0.5 < _PushClothMode;

		// how far from the player's path between this frame and the last, in 3D (cloth) or on the ground
		float3 cur = _PlayerPosition + float3(0, 1, 0);
		float3 old = _PlayerOldPosition + float3(0, 1, 0);
		float3 dir = normalize(old.zxy - cur.zxy);
		float3 fromCur = w.xyz - cur;
		float segLen = length(cur - old);
		float along = dot(dir.yzx, fromCur);
		bool before = along < 0 || segLen < 0.01;
		float dCur = length(cur - w.xyz);
		bool past = segLen < along;
		float dOld = length(old - w.xyz);
		float3 fn = rsqrt(dot(fromCur, fromCur)) * fromCur.zxy;
		float3 x1 = fn * dir.yzx;
		x1 = dir * fn.yzx - x1;
		float3 x2 = x1 * dir;
		x2 = dir.zxy * x1.yzx - x2;
		x2 = normalize(x2);
		float perp = dot(x2, fromCur);
		float d3 = before ? dCur : (past ? dOld : abs(perp));

		float2 dir2 = normalize(_PlayerOldPosition.xz - _PlayerPosition.xz);
		float2 from2 = w.xz - _PlayerPosition.xz;
		float seg2 = length(_PlayerPosition.xz - _PlayerOldPosition.xz);
		float along2 = dot(dir2, from2);
		bool before2 = along2 < 0 || seg2 < 0.01;
		float dCur2 = length(_PlayerPosition.xz - w.xz);
		bool past2 = seg2 < along2;
		float dOld2 = length(_PlayerOldPosition.xz - w.xz);
		float2 side = normalize(float2(dir2.y, -dir2.x));
		float perp2 = dot(side, from2);
		float d2 = before2 ? dCur2 : (past2 ? dOld2 : abs(perp2));
		float dist = cloth ? d3 : d2;

		float4 res;
		if (!(w.y < _PlayerPosition.y || 1 < dist))
		{
			float2 away2 = p.o2w[3].xz - _PlayerPosition.xz;
			float3 away = float3(away2.x, 0, away2.y) * rsqrt(dot(away2, away2));
			float f = 1 - min(dist, 1);
			float3 clothW = (1.0 / rsqrt(f)) * away;
			clothW = clothW * _PushDistance + w.xyz;
			float hf = h * f;
			float3 bent = hf * away;
			bent = bent * _PushDistance + w.xyz;
			float bentY = -hf * _PushDistance + bent.y;
			w.xyz = cloth ? clothW : float3(bent.x, bentY, bent.z);
			float4 o4 = float4(o, v.w);
			float l4 = length(o4);
			float4 back = w.y * p.w2o[1];
			back = p.w2o[0] * w.x + back;
			back = p.w2o[2] * w.z + back;
			back = p.w2o[3] * w.w + back;
			back = normalize(back);
			res = l4 * back;
		}
		else res = float4(o, v.w);
		wpOut = w.xyz;
		return res;
	}

	// Valheim's spherical normals: bent towards pointing out from the middle
	float3 WireVegNormal(float3 o, float3 n)
	{
		float3 s = o + float3(-0.0, -_SphereOffset, -0.0);
		s = normalize(s) - n;
		return _SphereNormals * s + n;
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
            #pragma multi_compile_local _ WIRE_MATERIAL_TABLE
            #pragma multi_compile_local _ WIRE_TEXTURE_ARRAYS
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt

			float4 _MainTex_ST;
			float4 _MossTex_ST;

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; float2 uv1 : TEXCOORD1; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float4 uv : TEXCOORD0; // main texture's, moss's
				float4 t0 : TEXCOORD1;
				float4 t1 : TEXCOORD2;
				float4 t2 : TEXCOORD3;
				float3 viewPos : TEXCOORD4;
				float3 objPos : TEXCOORD5;
				float3 view : TEXCOORD6;
				float3 sh : TEXCOORD7;
				nointerpolation uint piece : TEXCOORD8;
			};

			v2f vert(appdata v)
			{
				v2f o;
				uint id = WirePiece(v.id);
				WirePieceInst p = _WireInst[id];
				float3 unused;
				float4 op = WireVegVertex(p, v.vertex, v.uv1.y, unused);
				float3 n = WireVegNormal(op.xyz, v.normal);

				float4 w3 = op.y * p.o2w[1];
				w3 = p.o2w[0] * op.x + w3;
				w3 = p.o2w[2] * op.z + w3;
				float4 w4 = w3 + p.o2w[3];
				o.viewPos = mul(unity_MatrixV, w4).xyz;
				o.pos = mul(unity_MatrixVP, w4);
				o.uv.xy = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				o.uv.zw = v.uv * _MossTex_ST.xy + _MossTex_ST.zw;
				float3 worldPos = p.o2w[3].xyz * op.w + w3.xyz;

				float3 wn = normalize(float3(dot(n, p.w2o[0].xyz), dot(n, p.w2o[1].xyz), dot(n, p.w2o[2].xyz)));
				float3 wt = v.tangent.y * p.o2w[1].xyz;
				wt = p.o2w[0].xyz * v.tangent.x + wt;
				wt = p.o2w[2].xyz * v.tangent.z + wt;
				wt = normalize(wt);
				float sign = v.tangent.w * p.w2o[3].w;
				float3 wb = sign * cross(wn, wt);
				float3 vd = _WorldSpaceCameraPos.xyz - worldPos;
				o.view = float3(dot(vd, wt), dot(vd, wb), dot(vd, wn));
				o.t0 = float4(wt.x, wb.x, wn.x, worldPos.x);
				o.t1 = float4(wt.y, wb.y, wn.y, worldPos.y);
				o.t2 = float4(wt.z, wb.z, wn.z, worldPos.z);
				// ambient, second order part per vertex (Unity's SHEvalLinearL2)
				float4 vB = wn.xyzz * wn.yzzx;
				o.sh = float3(dot(unity_SHBr, vB), dot(unity_SHBg, vB), dot(unity_SHBb, vB)) + unity_SHC.rgb * (wn.x * wn.x - wn.y * wn.y);
				o.objPos = p.o2w[3].xyz;
				o.piece = id;
				return o;
			}

			float3 _SkyAlphaPosition;
			float _SnowGlintSize;
			float _SnowGlintDensity;
			float _SnowGlintStrength;
			float _SnowGlintNoiseDensity;
			float _SnowGlintNoiseAmount;
			float _SnowGlintViewAmount;
			float _SnowGlintTimeAmount;
			float _BumpScale;
			float _MossAlpha;
			float _MossBlend;
			float _MossNormal;
			float _MossTransition;
			float _Glossiness;
			float _Metallic;
			float4 _Color;
			float4 _EmissionColor;
			float _TwoSidedNormals;
			float _CamCull;
			float _AddSnow;
			float _SnowSparkleLum;
			float _AddRain;
			float _Wet;
			float _Cutoff;

			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _MossTex; SamplerState sampler_MossTex;
			Texture2D _EmissiveTex; SamplerState sampler_EmissiveTex;
			Texture2D _NoiseTex; SamplerState sampler_NoiseTex;
			Texture2D _SkyAlphaTexture; SamplerState sampler_SkyAlphaTexture;
			Texture3D _SnowGlintOffsetNoise; SamplerState sampler_SnowGlintOffsetNoise;

			#ifdef WIRE_MATERIAL_TABLE
#define WIRE_AddRain (WireMaterial(i.piece, 7).y)
#define WIRE_BumpScale (WireMaterial(i.piece, 5).x)
#define WIRE_Color (WireMaterial(i.piece, 0))
#define WIRE_Cutoff (WireMaterial(i.piece, 6).z)
#define WIRE_EmissionColor (WireMaterial(i.piece, 1))
#define WIRE_Glossiness (WireMaterial(i.piece, 4).x)
#define WIRE_Metallic (WireMaterial(i.piece, 4).y)
#define WIRE_MossAlpha (WireMaterial(i.piece, 5).y)
#define WIRE_MossBlend (WireMaterial(i.piece, 5).z)
#define WIRE_MossNormal (WireMaterial(i.piece, 5).w)
#define WIRE_MossTransition (WireMaterial(i.piece, 6).y)
#define WIRE_SnowSparkleLum (WireMaterial(i.piece, 7).z)
#define WIRE_TwoSidedNormals (WireMaterial(i.piece, 7).x)
#else
#define WIRE_AddRain _AddRain
#define WIRE_BumpScale _BumpScale
#define WIRE_Color _Color
#define WIRE_Cutoff _Cutoff
#define WIRE_EmissionColor _EmissionColor
#define WIRE_Glossiness _Glossiness
#define WIRE_Metallic _Metallic
#define WIRE_MossAlpha _MossAlpha
#define WIRE_MossBlend _MossBlend
#define WIRE_MossNormal _MossNormal
#define WIRE_MossTransition _MossTransition
#define WIRE_SnowSparkleLum _SnowSparkleLum
#define WIRE_TwoSidedNormals _TwoSidedNormals
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MainTex; SamplerState sampler_WireArray_MainTex;
float4 WireSample_MainTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.Sample(sampler_WireArray_MainTex,float3(uv,WireMaterial(piece, 8).x)); else sampled = _MainTex.Sample(sampler_MainTex,uv); return sampled; }
#define WIRE_SAMPLE_MainTex(uv) WireSample_MainTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MainTex(uv) _MainTex.Sample(sampler_MainTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_BumpMap; SamplerState sampler_WireArray_BumpMap;
float4 WireSample_BumpMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 2) != 0) sampled = _WireArray_BumpMap.Sample(sampler_WireArray_BumpMap,float3(uv,WireMaterial(piece, 8).y)); else sampled = _BumpMap.Sample(sampler_BumpMap,uv); return sampled; }
#define WIRE_SAMPLE_BumpMap(uv) WireSample_BumpMap(i.piece,(uv))
#else
#define WIRE_SAMPLE_BumpMap(uv) _BumpMap.Sample(sampler_BumpMap, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MossTex; SamplerState sampler_WireArray_MossTex;
float4 WireSample_MossTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 128) != 0) sampled = _WireArray_MossTex.Sample(sampler_WireArray_MossTex,float3(uv,WireMaterial(piece, 9).w)); else sampled = _MossTex.Sample(sampler_MossTex,uv); return sampled; }
#define WIRE_SAMPLE_MossTex(uv) WireSample_MossTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MossTex(uv) _MossTex.Sample(sampler_MossTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_EmissiveTex; SamplerState sampler_WireArray_EmissiveTex;
float4 WireSample_EmissiveTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 256) != 0) sampled = _WireArray_EmissiveTex.Sample(sampler_WireArray_EmissiveTex,float3(uv,WireMaterial(piece, 10).x)); else sampled = _EmissiveTex.Sample(sampler_EmissiveTex,uv); return sampled; }
#define WIRE_SAMPLE_EmissiveTex(uv) WireSample_EmissiveTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_EmissiveTex(uv) _EmissiveTex.Sample(sampler_EmissiveTex, (uv))
#endif
void frag(v2f i, bool front : SV_IsFrontFace, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				WireFadeClip(i.piece, i.pos.xy);
				// leaves right in front of the camera aren't drawn
				if (0.5 < _CamCull && length(i.viewPos) < 2) discard;
				float3 worldPos = float3(i.t0.w, i.t1.w, i.t2.w);

				float4 tex = WIRE_SAMPLE_MainTex(i.uv.xy);
				clip(tex.w * WIRE_Color.w - WIRE_Cutoff);
				float4 bm = WIRE_SAMPLE_BumpMap(i.uv.xy);
				bm.x = bm.w * bm.x;
				float3 nr;
				nr.xy = bm.xy + bm.xy;
				float2 nt = bm.xy * 2 - 1;
				nr.z = sqrt(1 - min(dot(nt, nt), 1));
				float3 n = WIRE_BumpScale * (nr - 1) + float3(0, 0, 1);
				if (0.5 < WIRE_TwoSidedNormals) n = front ? n : -n;

				
				float3 col = tex.xyz * WIRE_Color.xyz;
				float sum = dot(float3(1, 1, 1), tex.xyz);
				float gloss = WIRE_Glossiness * sum + WIRE_Glossiness;
				float up = dot(i.t1.xyz, n);

				// moss on top
				float4 ms = WIRE_SAMPLE_MossTex(i.uv.zw);
				float bl = saturate((1 - exp2(log2(sum) * 0.25)) * WIRE_MossBlend);
				float mt = saturate((up - WIRE_MossNormal) * (1.0 / WIRE_MossTransition));
				mt = (mt * mt) * (mt * -2 + 3);
				float m = max(bl, WIRE_MossAlpha) * mt;
				m = m * m;
				col = m * (ms.xyz - tex.xyz * WIRE_Color.xyz) + col;
				gloss = m * -gloss + gloss;

				float4 em = WIRE_SAMPLE_EmissiveTex(i.uv.xy);
				float3 glow = em.w * em.xyz;

				if (worldPos.y < 2000)
				{
					// open to the sky (rain, snow)
					float2 sn = (_NoiseTex.Sample(sampler_NoiseTex, worldPos.xz).xy - 0.5) * 0.003 + 0.5;
					sn = (worldPos.xz - _SkyAlphaPosition.xz) * 0.01 + sn;
					float sky = _SkyAlphaTexture.Sample(sampler_SkyAlphaTexture, sn).x;
					float dist = length(worldPos - _SkyAlphaPosition.xyz);
					float e = saturate((length(0.5 - sn) - 0.4) * 10.000001);
					float edge = 1 - (3 - 2 * e) * (e * e);
					float open = (dist - sky * 100) < 0.1 ? 1 : 1 - edge;
					if (0.5 < _AddSnow)
					{
						float north = length(float2(worldPos.x, worldPos.z + 4000));
						bool far = sin(atan2(worldPos.x, worldPos.z) * 20) * 100 + 12000 < north;
						float ash = length(float2(worldPos.x, worldPos.z - 4000));
						float ashEdge = sin(atan2(worldPos.x, worldPos.z - 4000) * 20) * 100 + 11987.5;
						float hi = saturate((i.objPos.y - 85) * 0.066667);
						float out2 = saturate((ash - ashEdge) * 0.04);
						float high = far ? 1 : (1 - out2) * hi;
						float u = saturate((n.y + 0.25) + (n.y + 0.25));
						u = (u * u) * (u * -2 + 3);
						float snow = open * (high * u);
						col = snow * (0.5 - col) + col;
					}
					float wetGloss = (open * _Wet) * (0.8 - gloss) + gloss;
					outGBuffer1.w = 0.5 < WIRE_AddRain ? wetGloss : gloss;
				}
				else outGBuffer1.w = gloss;

				// snow sparkle by brightness
				float lum = dot(float3(0.299, 0.587, 0.114), col);
				lum = lum * lum;
				lum = WIRE_SnowSparkleLum != 0 ? lum : 0;
				if (0 < lum)
				{
					float3 vt = normalize(i.view);
					float cd = length(worldPos - _WorldSpaceCameraPos.xyz);
					float dens = _SnowGlintDensity * 15;
					float size = 1 - (_SnowGlintDensity * _SnowGlintDensity * _SnowGlintSize) * 0.2;
					float lv = exp2(floor(log2(cd / _ProjectionParams.z * 0.3 + 3) * 2.641927) * 0.378512) * 0.1 - 0.2;
					float sc = 0.12 / lv;
					dens = dens * sc;
					float nd = sc * _SnowGlintNoiseDensity;
					float3 v3 = lv * vt;
					v3 = fmod(abs(v3), 1.0) * sign(v3);
					float ta = fmod(_SnowGlintTimeAmount * _Time.x, 1.0);
					ta = abs(ta - 0.5) * 0.2;
					float3 g = dens * worldPos + ta;
					g = _SnowGlintViewAmount * normalize(v3) + g;
					float3 cell = floor(g);
					g = g - cell;
					float3 off = _SnowGlintOffsetNoise.SampleLevel(sampler_SnowGlintOffsetNoise, nd * (cell * (1.0 / dens)), 0).xyz;
					off = fmod(_SnowGlintNoiseAmount * off + 0.5, 1.0);
					g = off * 0.5 + g - 0.75;
					float dd = dot(g, g);
					float lim = 1 - size;
					float gl = dd < lim ? saturate(((-dd - size + 1) / lim) * 20) : 0;
					gl = gl * _SnowGlintStrength;
					col = (lum * gl) * 0.5 + col;
				}

				
				float3 nw = normalize(float3(dot(i.t0.xyz, n), up, dot(i.t2.xyz, n)));
				float4 n4 = float4(nw, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				outGBuffer1.xyz = WIRE_Metallic * (col - 0.04) + 0.04;
				float3 diffuse = (-WIRE_Metallic * 0.96 + 0.96) * col;
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer2 = float4(nw * 0.5 + 0.5, 1);
				outEmission = float4(glow * WIRE_EmissionColor.xyz + amb * diffuse, 1);
			}
			
#undef WIRE_AddRain
#undef WIRE_BumpScale
#undef WIRE_Color
#undef WIRE_Cutoff
#undef WIRE_EmissionColor
#undef WIRE_Glossiness
#undef WIRE_Metallic
#undef WIRE_MossAlpha
#undef WIRE_MossBlend
#undef WIRE_MossNormal
#undef WIRE_MossTransition
#undef WIRE_SnowSparkleLum
#undef WIRE_TwoSidedNormals
#undef WIRE_SAMPLE_MainTex
#undef WIRE_SAMPLE_BumpMap
#undef WIRE_SAMPLE_MossTex
#undef WIRE_SAMPLE_EmissiveTex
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

			float4 _MainTex_ST;
			float4 _Color;
			float _Cutoff;
			Texture2D _MainTex; SamplerState sampler_MainTex;

			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; float2 uv1 : TEXCOORD1; uint id : SV_InstanceID; };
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
				float3 unused;
				float4 op = WireVegVertex(p, v.vertex, v.uv1.y, unused);
				float4 wp = op.y * p.o2w[1];
				wp = p.o2w[0] * op.x + wp;
				wp = p.o2w[2] * op.z + wp;
				wp = p.o2w[3] * op.w + wp;
				if (WIRE_CAST_BIAS.z != 0.0)
				{
					float3 n = WireVegNormal(op.xyz, v.normal);
					float3 wn = normalize(float3(dot(n, p.w2o[0].xyz), dot(n, p.w2o[1].xyz), dot(n, p.w2o[2].xyz)));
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

			#ifdef WIRE_MATERIAL_TABLE
#define WIRE_Color (WireMaterial(i.piece, 0))
#define WIRE_Cutoff (WireMaterial(i.piece, 6).z)
#else
#define WIRE_Color _Color
#define WIRE_Cutoff _Cutoff
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MainTex; SamplerState sampler_WireArray_MainTex;
float4 WireSample_MainTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.Sample(sampler_WireArray_MainTex,float3(uv,WireMaterial(piece, 8).x)); else sampled = _MainTex.Sample(sampler_MainTex,uv); return sampled; }
#define WIRE_SAMPLE_MainTex(uv) WireSample_MainTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MainTex(uv) _MainTex.Sample(sampler_MainTex, (uv))
#endif
float4 frag(v2f i) : SV_Target
			{
				WireFadeClip(i.piece, i.pos.xy);
				clip(WIRE_SAMPLE_MainTex(i.uv).w * WIRE_Color.w - WIRE_Cutoff);
				return 0;
			}
			
#undef WIRE_Color
#undef WIRE_Cutoff
#undef WIRE_SAMPLE_MainTex
ENDCG
		}
	}
}
