// Valheim's Custom/StaticRock (deferred + shadow caster), rewritten to read each part's matrices from a
// buffer so rocks and stone can be drawn with GPU-culled indirect draws, as WirePiece does for pieces.
// Written to follow Valheim's compiled programs op for op, so the result matches its pixels.
// Left out: the edge glow (_FRESNEL_ON, those materials stay Valheim's) and light probe proxy volumes
// (Valheim has none).
Shader "Hidden/WireRock" {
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
		_EmissiveTex ("Glow", 2D) = "white" {}
		[HDR] _EmissionColor ("Emissive color", Vector) = (0,0,0,1)
		_MetalTex ("Metal", 2D) = "white" {}
		_Metallic ("Metallic", Range(0, 1)) = 0
		_MetalGloss ("Metal Smoothness", Range(0, 1)) = 0
		_GlossMap ("Glossmap", 2D) = "white" {}
		[MaterialToggle] _UseGlossMap ("Use Glossmap", Float) = 0
		_Glossiness ("Base Smoothness", Range(0, 1)) = 0.5
		_MossTex ("Moss (RGB)", 2D) = "white" {}
		_MossAlpha ("Moss alpha", Range(0, 1)) = 1
		_MossBlend ("Texture blend", Range(0, 10)) = 0
		_MossColor ("Color", Vector) = (1,1,1,1)
		_MossGloss ("Smoothness", Range(0, 1)) = 0
		_MossNormal ("Normal Blend", Range(0, 1)) = 0.5
		_MossTransition ("Transition Size", Float) = 0.1
		_BumpMap ("Normal Map", 2D) = "bump" {}
		_BumpScale ("Normal strength", Range(0, 5)) = 1
		_WaterlineOffset ("Waterline offset", Float) = 0
		[MaterialToggle] _TriplanarMap ("Use triplanar mapping", Float) = 0
		_TriplanarScale ("Triplanar scale", Float) = 1
		[MaterialToggle] _AddSnow ("Add Snow", Float) = 1
		[MaterialToggle] _AddRain ("Add Rain", Float) = 1
		_WireIsMarble ("", Float) = 0
		_RippleDistance ("Noise distance", Float) = 0
		_RippleFreq ("Noise freq", Float) = 1
		// Valheim's casts from the back faces' side culled; the point lights' cached maps draw both (Instancing.FaceDraw)
		[Enum(Off,0,Back,2)] _Cull ("", Float) = 2
		// 1: the material has GPU instancing off. Valheim then draws it with its older-target program, which
		// ignores the normal strength and works out the ambient per vertex.
		_WireNoInst ("", Float) = 0
	}

	CGINCLUDE
	#include "WireBatch.cginc"

	float _RippleDistance;
	float _RippleFreq;
	float _WireNoInst;

	// Valheim's ripple: the vertex moved by a wave of its world position, in object space
	float3 WireRockRipple(WirePieceInst p, float4 v)
	{
		float3 w = p.o2w[1].xyz * v.y;
		w = p.o2w[0].xyz * v.x + w;
		w = p.o2w[2].xyz * v.z + w;
		w = w + p.o2w[3].xyz;
		float3 a = (w.yzy + w.zxx) * _RippleFreq;
		float3 s = sin(a);
		float3 r = sin(a.xyx * float3(0.568562, 0.457431, 0.642344)) * s;
		r = r * _RippleDistance;
		float3 d = r.y * p.w2o[1].xyz;
		d = p.w2o[0].xyz * r.x + d;
		d = p.w2o[2].xyz * r.z + d;
		return d + v.xyz;
	}
	ENDCG

	SubShader {
		Tags { "RenderType"="Opaque" "DisableBatching"="True" }
		LOD 200

		Pass {
			Name "DEFERRED"
			Tags { "LightMode"="Deferred" }
			CGPROGRAM
			#pragma target 4.5
            #pragma multi_compile_local _ WIRE_MATERIAL_TABLE
            #pragma multi_compile_local _ WIRE_TEXTURE_ARRAYS
			#pragma vertex vert
			#pragma fragment frag
			#pragma exclude_renderers nomrt

			float _TriplanarMap;
			float4 _MainTex_ST;
			float4 _MossTex_ST;

			struct appdata { float4 vertex : POSITION; float4 tangent : TANGENT; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float4 uv : TEXCOORD0; // main texture's, moss's
				float4 t0 : TEXCOORD1;
				float4 t1 : TEXCOORD2;
				float4 t2 : TEXCOORD3;
				float3 view : TEXCOORD4;
				float3 sh : TEXCOORD6;
				nointerpolation uint piece : TEXCOORD7;
			};

			v2f vert(appdata v)
			{
				v2f o;
				uint id = WirePiece(v.id);
				WirePieceInst p = _WireInst[id];
				float3 pos = WireRockRipple(p, v.vertex);

				float3 tan; float tanW;
				if (_TriplanarMap != 0)
				{
					float3 n = v.normal.y * p.o2w[1].xyz;
					n = p.o2w[0].xyz * v.normal.x + n;
					n = p.o2w[2].xyz * v.normal.z + n;
					n = normalize(n);
					if (abs(n.x) < abs(n.y) && abs(n.z) < abs(n.y)) tan = normalize(p.w2o[0].xyz);
					else if (abs(n.y) < abs(n.x) && abs(n.z) < abs(n.x)) tan = normalize(p.w2o[1].xyz);
					else tan = normalize(p.w2o[0].xyz);
					tanW = 1.0;
				}
				else { tan = v.tangent.xyz; tanW = v.tangent.w; }

				float4 w4 = pos.y * p.o2w[1];
				w4 = p.o2w[0] * pos.x + w4;
				w4 = p.o2w[2] * pos.z + w4;
				float4 wp = w4 + p.o2w[3];
				o.pos = mul(unity_MatrixVP, wp);
				o.uv.xy = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				o.uv.zw = v.uv * _MossTex_ST.xy + _MossTex_ST.zw;
				float3 worldPos = p.o2w[3].xyz * v.vertex.w + w4.xyz;

				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float3 wt = tan.y * p.o2w[1].xyz;
				wt = p.o2w[0].xyz * tan.x + wt;
				wt = p.o2w[2].xyz * tan.z + wt;
				wt = normalize(wt);
				float sign = tanW * p.w2o[3].w;
				float3 wb = sign * cross(wn, wt);
				float3 vd = _WorldSpaceCameraPos.xyz - worldPos;
				o.view = float3(dot(vd, wt), dot(vd, wb), dot(vd, wn));
				o.t0 = float4(wt.x, wb.x, wn.x, worldPos.x);
				o.t1 = float4(wt.y, wb.y, wn.y, worldPos.y);
				o.t2 = float4(wt.z, wb.z, wn.z, worldPos.z);
				// ambient, second order part per vertex (Unity's SHEvalLinearL2)
				float4 vB = wn.xyzz * wn.yzzx;
				o.sh = float3(dot(unity_SHBr, vB), dot(unity_SHBg, vB), dot(unity_SHBb, vB)) + unity_SHC.rgb * (wn.x * wn.x - wn.y * wn.y);
				// instancing off: all of it here (ShadeSH9)
				if (_WireNoInst > 0.5)
				{
					float4 n4 = float4(wn, 1);
					o.sh = max(o.sh + float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)), 0);
				}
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
			float4 _MossColor;
			float _MossAlpha;
			float _MossBlend;
			float _MossNormal;
			float _MossGloss;
			float _MossTransition;
			float _Wet;
			float _WaterlineOffset;
			float4 _EmissionColor;
			float _Glossiness;
			float _Metallic;
			float _MetalGloss;
			float4 _Color;
			float _AddSnow;
			float _AddRain;
			float _UseGlossMap;
			float _TriplanarScale;
			float4 _MainTex_TexelSize;

			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _GlossMap; SamplerState sampler_GlossMap;
			Texture2D _MetalTex; SamplerState sampler_MetalTex;
			Texture2D _NoiseTex; SamplerState sampler_NoiseTex;
			Texture2D _SkyAlphaTexture; SamplerState sampler_SkyAlphaTexture;
			Texture2D _MossTex; SamplerState sampler_MossTex;
			Texture3D _SnowGlintOffsetNoise; SamplerState sampler_SnowGlintOffsetNoise;
			Texture2D _EmissiveTex; SamplerState sampler_EmissiveTex;

			#ifdef WIRE_MATERIAL_TABLE
#define WIRE_AddRain (WireMaterial(i.piece, 7).y)
#define WIRE_BumpScale (WireMaterial(i.piece, 5).x)
#define WIRE_Color (WireMaterial(i.piece, 0))
#define WIRE_EmissionColor (WireMaterial(i.piece, 1))
#define WIRE_Glossiness (WireMaterial(i.piece, 4).x)
#define WIRE_MetalGloss (WireMaterial(i.piece, 4).w)
#define WIRE_Metallic (WireMaterial(i.piece, 4).y)
#define WIRE_MossAlpha (WireMaterial(i.piece, 5).y)
#define WIRE_MossBlend (WireMaterial(i.piece, 5).z)
#define WIRE_MossColor (WireMaterial(i.piece, 3))
#define WIRE_MossGloss (WireMaterial(i.piece, 6).x)
#define WIRE_MossNormal (WireMaterial(i.piece, 5).w)
#define WIRE_MossTransition (WireMaterial(i.piece, 6).y)
#define WIRE_UseGlossMap (WireMaterial(i.piece, 7).w)
#define WIRE_WaterlineOffset (WireMaterial(i.piece, 6).w)
#else
#define WIRE_AddRain _AddRain
#define WIRE_BumpScale _BumpScale
#define WIRE_Color _Color
#define WIRE_EmissionColor _EmissionColor
#define WIRE_Glossiness _Glossiness
#define WIRE_MetalGloss _MetalGloss
#define WIRE_Metallic _Metallic
#define WIRE_MossAlpha _MossAlpha
#define WIRE_MossBlend _MossBlend
#define WIRE_MossColor _MossColor
#define WIRE_MossGloss _MossGloss
#define WIRE_MossNormal _MossNormal
#define WIRE_MossTransition _MossTransition
#define WIRE_UseGlossMap _UseGlossMap
#define WIRE_WaterlineOffset _WaterlineOffset
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MainTex; SamplerState sampler_WireArray_MainTex;
float4 WireSample_MainTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.Sample(sampler_WireArray_MainTex,float3(uv,WireMaterial(piece, 8).x)); else sampled = _MainTex.Sample(sampler_MainTex,uv); return sampled; }
#define WIRE_SAMPLE_MainTex(uv) WireSample_MainTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MainTex(uv) _MainTex.Sample(sampler_MainTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_MainTex(uint piece,float2 uv,float2 dx,float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.SampleGrad(sampler_WireArray_MainTex,float3(uv,WireMaterial(piece, 8).x),dx,dy); else sampled = _MainTex.SampleGrad(sampler_MainTex,uv,dx,dy); return sampled; }
#define WIRE_GRAD_MainTex(uv, dx, dy) WireGrad_MainTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_MainTex(uv, dx, dy) _MainTex.SampleGrad(sampler_MainTex, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_BumpMap; SamplerState sampler_WireArray_BumpMap;
float4 WireSample_BumpMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 2) != 0) sampled = _WireArray_BumpMap.Sample(sampler_WireArray_BumpMap,float3(uv,WireMaterial(piece, 8).y)); else sampled = _BumpMap.Sample(sampler_BumpMap,uv); return sampled; }
#define WIRE_SAMPLE_BumpMap(uv) WireSample_BumpMap(i.piece,(uv))
#else
#define WIRE_SAMPLE_BumpMap(uv) _BumpMap.Sample(sampler_BumpMap, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_BumpMap(uint piece,float2 uv,float2 dx,float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 2) != 0) sampled = _WireArray_BumpMap.SampleGrad(sampler_WireArray_BumpMap,float3(uv,WireMaterial(piece, 8).y),dx,dy); else sampled = _BumpMap.SampleGrad(sampler_BumpMap,uv,dx,dy); return sampled; }
#define WIRE_GRAD_BumpMap(uv, dx, dy) WireGrad_BumpMap(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_BumpMap(uv, dx, dy) _BumpMap.SampleGrad(sampler_BumpMap, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MetalTex; SamplerState sampler_WireArray_MetalTex;
float4 WireSample_MetalTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 32) != 0) sampled = _WireArray_MetalTex.Sample(sampler_WireArray_MetalTex,float3(uv,WireMaterial(piece, 9).y)); else sampled = _MetalTex.Sample(sampler_MetalTex,uv); return sampled; }
#define WIRE_SAMPLE_MetalTex(uv) WireSample_MetalTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MetalTex(uv) _MetalTex.Sample(sampler_MetalTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_MetalTex(uint piece,float2 uv,float2 dx,float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 32) != 0) sampled = _WireArray_MetalTex.SampleGrad(sampler_WireArray_MetalTex,float3(uv,WireMaterial(piece, 9).y),dx,dy); else sampled = _MetalTex.SampleGrad(sampler_MetalTex,uv,dx,dy); return sampled; }
#define WIRE_GRAD_MetalTex(uv, dx, dy) WireGrad_MetalTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_MetalTex(uv, dx, dy) _MetalTex.SampleGrad(sampler_MetalTex, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_GlossMap; SamplerState sampler_WireArray_GlossMap;
float4 WireSample_GlossMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 64) != 0) sampled = _WireArray_GlossMap.Sample(sampler_WireArray_GlossMap,float3(uv,WireMaterial(piece, 9).z)); else sampled = _GlossMap.Sample(sampler_GlossMap,uv); return sampled; }
#define WIRE_SAMPLE_GlossMap(uv) WireSample_GlossMap(i.piece,(uv))
#else
#define WIRE_SAMPLE_GlossMap(uv) _GlossMap.Sample(sampler_GlossMap, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_GlossMap(uint piece,float2 uv,float2 dx,float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 64) != 0) sampled = _WireArray_GlossMap.SampleGrad(sampler_WireArray_GlossMap,float3(uv,WireMaterial(piece, 9).z),dx,dy); else sampled = _GlossMap.SampleGrad(sampler_GlossMap,uv,dx,dy); return sampled; }
#define WIRE_GRAD_GlossMap(uv, dx, dy) WireGrad_GlossMap(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_GlossMap(uv, dx, dy) _GlossMap.SampleGrad(sampler_GlossMap, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MossTex; SamplerState sampler_WireArray_MossTex;
float4 WireSample_MossTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 128) != 0) sampled = _WireArray_MossTex.Sample(sampler_WireArray_MossTex,float3(uv,WireMaterial(piece, 9).w)); else sampled = _MossTex.Sample(sampler_MossTex,uv); return sampled; }
#define WIRE_SAMPLE_MossTex(uv) WireSample_MossTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MossTex(uv) _MossTex.Sample(sampler_MossTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_MossTex(uint piece,float2 uv,float2 dx,float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 128) != 0) sampled = _WireArray_MossTex.SampleGrad(sampler_WireArray_MossTex,float3(uv,WireMaterial(piece, 9).w),dx,dy); else sampled = _MossTex.SampleGrad(sampler_MossTex,uv,dx,dy); return sampled; }
#define WIRE_GRAD_MossTex(uv, dx, dy) WireGrad_MossTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_MossTex(uv, dx, dy) _MossTex.SampleGrad(sampler_MossTex, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_EmissiveTex; SamplerState sampler_WireArray_EmissiveTex;
float4 WireSample_EmissiveTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 256) != 0) sampled = _WireArray_EmissiveTex.Sample(sampler_WireArray_EmissiveTex,float3(uv,WireMaterial(piece, 10).x)); else sampled = _EmissiveTex.Sample(sampler_EmissiveTex,uv); return sampled; }
#define WIRE_SAMPLE_EmissiveTex(uv) WireSample_EmissiveTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_EmissiveTex(uv) _EmissiveTex.Sample(sampler_EmissiveTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_EmissiveTex(uint piece,float2 uv,float2 dx,float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 256) != 0) sampled = _WireArray_EmissiveTex.SampleGrad(sampler_WireArray_EmissiveTex,float3(uv,WireMaterial(piece, 10).x),dx,dy); else sampled = _EmissiveTex.SampleGrad(sampler_EmissiveTex,uv,dx,dy); return sampled; }
#define WIRE_GRAD_EmissiveTex(uv, dx, dy) WireGrad_EmissiveTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_EmissiveTex(uv, dx, dy) _EmissiveTex.SampleGrad(sampler_EmissiveTex, (uv), (dx), (dy))
#endif
float _WireIsMarble;
void frag(v2f i, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				WireFadeClip(i.piece, i.pos.xy);
				float3 worldPos = float3(i.t0.w, i.t1.w, i.t2.w);
				float3 vn = float3(i.t0.z, i.t1.z, i.t2.z);

				// near the water line: darker and wetter
				float2 wk = saturate((worldPos.y - (WIRE_WaterlineOffset + float2(30, 27))) * float2(5, asfloat(0x3eaaaaab)));
				float dry = -(wk.x * -2 + 3) * (wk.x * wk.x) + 1;
				float wetLine = (wk.y * wk.y) * (wk.y * -2 + 3);
				bool tri = _TriplanarMap != 0;

				float2 ax = worldPos.zy * _TriplanarScale;
				float2 ay = worldPos.xz * _TriplanarScale;
				float2 az = worldPos.xy * _TriplanarScale;
				float2 uvX = float2(ax.x, -sign(vn.x) * ax.y);
				float2 uvY = float2(ay.x, -sign(vn.y) * ay.y);
				float2 uvZ = float2(az.x, sign(vn.z) * az.y);
				float3 bw = abs(vn.xzy) * abs(vn.xzy);
				bw = bw * bw;
				float sxz = bw.y + bw.x;
				float wx = 0 < sxz ? bw.x / sxz : 0;
				float wy = bw.z;

				// Only the reads this rock uses: three-sided mapping or plain, not both (Valheim
				// does both and throws one away), and none for what it multiplies by zero. The
				// gradients are taken out here, so the reads can sit in branches and still pick
				// the same mip levels.
				float2 gx = ddx(i.uv.xy), gy = ddy(i.uv.xy), wgx = ddx(i.uv.zw), wgy = ddy(i.uv.zw);
				float2 xx = ddx(uvX), xy = ddy(uvX), yx = ddx(uvY), yy = ddy(uvY), zx = ddx(uvZ), zy = ddy(uvZ);
				#define WIRE_TRI(name, swz) lerp(lerp(WIRE_GRAD_##name(uvZ, zx, zy).swz, WIRE_GRAD_##name(uvX, xx, xy).swz, wx), WIRE_GRAD_##name(uvY, yx, yy).swz, wy)

				float3 pk;
				float3 tex;
				[branch] if (tri)
				{
					pk = WIRE_TRI(BumpMap, xyw);
					tex = WIRE_TRI(MainTex, xyz);
				}
				else
				{
					pk = WIRE_GRAD_BumpMap(i.uv.xy, gx, gy).xyw;
					tex = WIRE_GRAD_MainTex(i.uv.xy, gx, gy).xyz;
				}
				float3 n;
				n.xy = (float2(pk.z * pk.x, pk.y) * 2 - 1) * (_WireNoInst > 0.5 ? 1.0 : WIRE_BumpScale);
				n.z = sqrt(1 - min(dot(n.xy, n.xy), 1));
				float3 nHalf = (n + float3(-0.0, -0.0, -1)) * 0.5 + float3(0, 0, 1);

				float3 albedo = tex * WIRE_Color.xyz;
				float sum = dot(float3(1, 1, 1), tex);

				float gloss;
				[branch] if (WIRE_UseGlossMap != 0)
				{
					float g;
					[branch] if (tri) g = WIRE_TRI(GlossMap, x);
					else g = WIRE_GRAD_GlossMap(i.uv.xy, gx, gy).x;
					gloss = g * WIRE_Glossiness;
				}
				else gloss = WIRE_Glossiness * sum + WIRE_Glossiness;

				float metal = 0;
				[branch] if (WIRE_Metallic != 0)
				{
					float2 mt;
					[branch] if (tri) mt = WIRE_TRI(MetalTex, xw);
					else mt = WIRE_GRAD_MetalTex(i.uv.xy, gx, gy).xw;
					metal = (mt.y * mt.x) * WIRE_Metallic;
				}
				gloss = max(gloss, metal * WIRE_MetalGloss);

				// open to the sky (rain)
				float2 sn = (_NoiseTex.Sample(sampler_NoiseTex, worldPos.xz).xy - 0.5) * 0.003 + 0.5;
				sn = (worldPos.xz - _SkyAlphaPosition.xz) * 0.01 + sn;
				float sky = _SkyAlphaTexture.Sample(sampler_SkyAlphaTexture, sn).x;
				float dist = length(worldPos - _SkyAlphaPosition.xyz);
				float e = saturate((length(0.5 - sn) - 0.4) * 10.000001);
				float edge = 1 - (3 - 2 * e) * (e * e);
				float open = (dist - sky * 100) < 0.1 ? 1 : 1 - edge;
				bool below = worldPos.y < 2000;
				if (0.5 < WIRE_AddRain && below) gloss = (open * _Wet) * (0.8 - gloss) + gloss;
				float up = dot(i.t1.xyz, n);

				// moss on top
				float bl = saturate((1 - pow(sum, 0.25)) * WIRE_MossBlend);
				float inv = 1.0 / WIRE_MossTransition;
				float mt2 = saturate((up - WIRE_MossNormal) * inv);
				mt2 = (mt2 * mt2) * (mt2 * -2 + 3);
				float m = max(bl, WIRE_MossAlpha) * mt2;
				m = m * (1 - dry);
				m = min(m * m, 1);
				float4 ms;
				[branch] if (tri) ms = WIRE_TRI(MossTex, xyzw);
				else ms = WIRE_GRAD_MossTex(i.uv.zw, wgx, wgy);
				float moss = (ms.w * WIRE_MossColor.w) * m;
				float3 col = moss * (ms.xyz * WIRE_MossColor.xyz - albedo) + albedo;
				gloss = moss * (WIRE_MossGloss - gloss) + gloss;
				metal = moss * -metal + metal;
				n = moss * (nHalf - n) + n;

				if (0.5 < _AddSnow && below)
				{
					float3 vt = normalize(i.view);
					float north = sqrt(dot(float2(i.t0.w, i.t2.w + 4000), float2(i.t0.w, i.t2.w + 4000)));
					float ha = saturate((i.t1.w - 90) * 0.05);
					float high = sin(atan2(i.t0.w, i.t2.w) * 20) * 100 + 12000 < north ? 1 : (ha * ha) * (ha * -2 + 3);
					float u = saturate((up - 0.55) * asfloat(0x40d55558));
					float snow = high * ((u * u) * (u * -2 + 3));
					// no snow here: everything below would leave the pixel as it is
					[branch] if (snow > 0)
					{
					float3 snowed = snow * (0.5 - col) + col;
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
					gl = snow * (gl * _SnowGlintStrength);
					col = gl * 0.5 + snowed;
					n = snow * (nHalf - n) + n;
					gloss = snow * (0.5 - gloss) + gloss;
					metal = snow * -metal + metal;
					}
				}

				float4 em = 0;
				[branch] if (any(WIRE_EmissionColor.xyz != 0))
				{
					[branch] if (tri) em = WIRE_TRI(EmissiveTex, xyzw);
					else em = WIRE_GRAD_EmissiveTex(i.uv.xy, gx, gy);
				}
				float3 glow = em.w * em.xyz;

				outGBuffer1.w = saturate((wetLine * dry) * (0.8 - gloss) + gloss);
				col = dry * (col * -0.4) + col;
				float3 nw = normalize(float3(dot(i.t0.xyz, n), dot(i.t1.xyz, n), dot(i.t2.xyz, n)));
				float4 n4 = float4(nw, 1);
				float3 amb = _WireNoInst > 0.5 ? i.sh : max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				outGBuffer1.xyz = metal * (col - 0.04) + 0.04;
				float3 diffuse = (-metal * 0.96 + 0.96) * col;
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer2 = float4(nw * 0.5 + 0.5, _WireIsMarble != 0 ? 1.0 / 3 : 1); // the reflections look for it
				outEmission = float4(glow * WIRE_EmissionColor.xyz + diffuse * amb, 1);
			}
			
#undef WIRE_TRI
#undef WIRE_AddRain
#undef WIRE_BumpScale
#undef WIRE_Color
#undef WIRE_EmissionColor
#undef WIRE_Glossiness
#undef WIRE_MetalGloss
#undef WIRE_Metallic
#undef WIRE_MossAlpha
#undef WIRE_MossBlend
#undef WIRE_MossColor
#undef WIRE_MossGloss
#undef WIRE_MossNormal
#undef WIRE_MossTransition
#undef WIRE_UseGlossMap
#undef WIRE_WaterlineOffset
#undef WIRE_SAMPLE_MainTex
#undef WIRE_GRAD_MainTex
#undef WIRE_SAMPLE_BumpMap
#undef WIRE_GRAD_BumpMap
#undef WIRE_SAMPLE_MetalTex
#undef WIRE_GRAD_MetalTex
#undef WIRE_SAMPLE_GlossMap
#undef WIRE_GRAD_GlossMap
#undef WIRE_SAMPLE_MossTex
#undef WIRE_GRAD_MossTex
#undef WIRE_SAMPLE_EmissiveTex
#undef WIRE_GRAD_EmissiveTex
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

			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				nointerpolation uint piece : TEXCOORD0;
				WIRE_CAST_CUT
			};

			v2f vert(appdata v)
			{
				v2f o = (v2f)0;
				uint id = WireCastPiece(v.id);
				if (WireCastOff(id)) return o; // outside this sun cascade: nothing of it drawn there
				WirePieceInst p = _WireInst[id];
				float3 pos = WireRockRipple(p, v.vertex);
				float4 wp = pos.y * p.o2w[1];
				wp = p.o2w[0] * pos.x + wp;
				wp = p.o2w[2] * pos.z + wp;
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
				o.piece = id;
				return o;
			}

			float4 frag(v2f i) : SV_Target
			{
				WireFadeClip(i.piece, i.pos.xy);
				return 0;
			}
			ENDCG
		}
	}
}
