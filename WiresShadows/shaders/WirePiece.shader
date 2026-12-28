// Valheim's Custom/Piece (deferred + shadow caster), rewritten to read each piece's matrices
// from a buffer so pieces can be drawn with GPU-culled indirect draws.
// Written to follow Valheim's compiled programs op for op, so the result matches its pixels.
Shader "Hidden/WirePiece" {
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

		_TriplanarFoldout ("# Triplanar", Float) = 0
		[MaterialToggle] _TriplanarMap ("Use Triplanar Mapping", Float) = 0
		[MaterialToggle] _TriplanarLocalPos ("Triplanar Uses Local Position", Float) = 0
		_TriplanarScale ("Triplanar Scale", Float) = 1
		_ColorFoldout ("# Color", Float) = 0
		_MainTex ("Albedo (RGB)&&", 2D) = "white" {}
		_Color ("Color", Vector) = (1,1,1,1)
		_MainTex_ST ("MainTex_ST&&", Vector) = (1,1,0,0)
		_Cutoff ("Alpha Cutoff", Range(0, 1)) = 0
		_EmissionSpacer ("## ", Float) = 0
		_EmissionMap ("Glow&&", 2D) = "white" {}
		_EmissionColor ("Emissive", Vector) = (0,0,0,0)
		_SmoothnessFoldout ("# Smoothness and Metal", Float) = 0
		_MetallicTex ("Metal Mask&&", 2D) = "white" {}
		_Metallic ("Metallic", Range(0, 1)) = 0
		[HDR] _MetalColor ("Metal Color", Vector) = (1,1,1,1)
		[Space(8)] _Glossiness ("Base Smoothness", Range(0, 1)) = 0.5
		_MetallicAlphaGloss ("Metal Smoothness", Range(0, 1)) = 0
		_NormalFoldout ("# Normal", Float) = 0
		_BumpMap ("Normal Map&&", 2D) = "bump" {}
		_BumpScale ("Normal intensity", Float) = 1
		[MaterialToggle] _TwoSidedNormals ("Double-Sided Normals", Float) = 0
		_NoiseFoldout ("# Value Noise", Float) = 0
		_NoiseTex ("Noise Texture&", 2D) = "white" {}
		_ValueNoise ("Strength", Float) = 0.5
		_RippleDistance ("Size", Float) = 0
		_RippleFreq ("Frequency", Float) = 1
		[Enum(Pixel,0 ,Vertex,1)] _ValueNoiseVertex ("Value Noise Type", Float) = 0
		_MiscFoldout ("# Misc. Settings", Float) = 0
		[Enum(Off,0,Back,2)] _Cull ("Culling", Float) = 2
		[MaterialToggle] _AddRain ("Add Rain", Float) = 1
		_WireIsMarble ("", Float) = 0
		[MaterialToggle] _AddSnow ("Add Snow", Int) = 1
		[MaterialToggle] _MoveableObject ("Non-Static Object", Float) = 0
		_UVOffset ("", Vector) = (0,0,0,0)
		_TakingAshlandsDamage ("", Float) = 0
		_SnowLevel ("", Float) = 0
	}

	CGINCLUDE
	#include "WireBatch.cginc"

	float _RippleFreq;
	float _ValueNoiseVertex;
	float _TriplanarMap;
	float _TriplanarLocalPos;
	float _TriplanarScale;
	float4 _MainTex_ST;
	float _Cutoff;
	float _Metallic;
	float4 _MetalColor;
	float4 _UVOffset;
    #ifdef WIRE_UV_INSTANCE
    StructuredBuffer<float4> _WireUVOffsets;
    #endif
	float4 _Color;
	float _ValueNoise;
	float _RippleDistance;

	// Ripple and per-piece tone, as Valheim's vertex program does it
	void WireRipple(WirePieceInst p, float4 v, out float3 world0, out precise float3 pos, out float tone)
	{
		precise float3 w = p.o2w[1].xyz * v.y;
		w = p.o2w[0].xyz * v.x + w;
		w = p.o2w[2].xyz * v.z + w;
		w = w + p.o2w[3].xyz;
		world0 = w;
		precise float3 a = (w.yzy + w.zxx) * _RippleFreq;
		precise float3 s = sin(a);
		precise float3 r = sin(a.xyx * float3(0.568562, 0.457431, 0.642344)) * s;
		r = r * _RippleDistance;
		precise float3 d = (r.y * 0.4) * p.w2o[1].xyz;
		d = p.w2o[0].xyz * r.x + d;
		d = p.w2o[2].xyz * r.z + d;
		pos = d + v.xyz;
		float h;
		if (0.5 < _ValueNoiseVertex)
			h = frac(sin(dot(w.zz + w.xy, float2(12.9898, 78.233))) * 43758.546875);
		else
			h = frac(sin(dot(p.o2w[3].zz + p.o2w[3].xy, float2(12.9898, 78.233))) * 43758.546875);
		tone = (h * _ValueNoise - 0.5 * _ValueNoise) + 1.0;
	}

	// Where a point lands on screen. The depth pass and the visible one must agree to the last bit.
	float4 WireOnScreen(WirePieceInst p, float3 pos, out float4 rel)
	{
		precise float4 w4 = pos.y * p.o2w[1];
		w4 = p.o2w[0] * pos.x + w4;
		w4 = p.o2w[2] * pos.z + w4;
		precise float4 wp = w4 + p.o2w[3];
		precise float4 c = wp.x * unity_MatrixVP._m00_m10_m20_m30 + wp.y * unity_MatrixVP._m01_m11_m21_m31 + wp.z * unity_MatrixVP._m02_m12_m22_m32 + wp.w * unity_MatrixVP._m03_m13_m23_m33;
		rel = w4;
		return c;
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
            #pragma multi_compile_local _ WIRE_UV_INSTANCE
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
				float4 color : TEXCOORD4;
				float3 local : TEXCOORD5;
				float3 view : TEXCOORD6;
				float3 sh : TEXCOORD8;
				nointerpolation uint piece : TEXCOORD7;
			};

			v2f vert(appdata v)
			{
				v2f o;
				uint id = WirePiece(v.id);
				WirePieceInst p = _WireInst[id];
				float3 world0, pos; float tone;
				WireRipple(p, v.vertex, world0, pos, tone);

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

				float4 w4;
				o.pos = WireOnScreen(p, pos, w4);
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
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
				o.color = float4(tone, tone, tone, 1.0);
				o.local = pos;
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
			float _MetallicAlphaGloss;
			float _Glossiness;
			float4 _MainTex_TexelSize;
			float _AddRain;
			float _TwoSidedNormals;
			float _Wet;
			int _MoveableObject;
			int _AddSnow;
			float _TakingAshlandsDamage;
			float4 _EmissionColor;

			Texture2D _BumpMap; SamplerState sampler_BumpMap;
			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _MetallicTex; SamplerState sampler_MetallicTex;
			Texture2D _NoiseTex; SamplerState sampler_NoiseTex;
			Texture2D _SkyAlphaTexture; SamplerState sampler_SkyAlphaTexture;
			Texture3D _SnowGlintOffsetNoise; SamplerState sampler_SnowGlintOffsetNoise;
			Texture2D _EmissionMap; SamplerState sampler_EmissionMap;
			Texture3D _AshlandsWearTexture; SamplerState sampler_AshlandsWearTexture;

			// Valheim's pixel-snapped position: moves p to the centre of the texel the uv sits in
			float3 Snap(float2 uv, float3 p)
			{
				float2 d = floor(uv * _MainTex_TexelSize.zw) / _MainTex_TexelSize.zw;
				d = _MainTex_TexelSize.xy * 0.5 + d;
				d = d - uv;
				float2 dx = ddx(uv.yx);
				float2 dy = ddy(uv.yx);
				float inv = 1.0 / (dx.y * dy.x - dx.x * dy.y);
				float4 m = inv * float4(dy.xy * float2(1, -1), dx.xy * float2(-1, 1));
				float a = dot(m.xy, d);
				float b = dot(m.zw, d);
				return clamp(ddx(p) * a + ddy(p) * b, -1, 1);
			}

			#ifdef WIRE_MATERIAL_TABLE
#define WIRE_AddRain (WireMaterial(i.piece, 7).y)
#define WIRE_BumpScale (WireMaterial(i.piece, 5).x)
#define WIRE_Color (WireMaterial(i.piece, 0))
#define WIRE_Cutoff (WireMaterial(i.piece, 6).z)
#define WIRE_EmissionColor (WireMaterial(i.piece, 1))
#define WIRE_Glossiness (WireMaterial(i.piece, 4).x)
#define WIRE_MetalColor (WireMaterial(i.piece, 2))
#define WIRE_Metallic (WireMaterial(i.piece, 4).y)
#define WIRE_MetallicAlphaGloss (WireMaterial(i.piece, 4).z)
#define WIRE_TwoSidedNormals (WireMaterial(i.piece, 7).x)
#else
#define WIRE_AddRain _AddRain
#define WIRE_BumpScale _BumpScale
#define WIRE_Color _Color
#define WIRE_Cutoff _Cutoff
#define WIRE_EmissionColor _EmissionColor
#define WIRE_Glossiness _Glossiness
#define WIRE_MetalColor _MetalColor
#define WIRE_Metallic _Metallic
#define WIRE_MetallicAlphaGloss _MetallicAlphaGloss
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
float4 WireGrad_MainTex(uint piece, float2 uv, float2 dx, float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.SampleGrad(sampler_WireArray_MainTex, float3(uv, WireMaterial(piece, 8).x), dx, dy); else sampled = _MainTex.SampleGrad(sampler_MainTex, uv, dx, dy); return sampled; }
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
float4 WireGrad_BumpMap(uint piece, float2 uv, float2 dx, float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 2) != 0) sampled = _WireArray_BumpMap.SampleGrad(sampler_WireArray_BumpMap, float3(uv, WireMaterial(piece, 8).y), dx, dy); else sampled = _BumpMap.SampleGrad(sampler_BumpMap, uv, dx, dy); return sampled; }
#define WIRE_GRAD_BumpMap(uv, dx, dy) WireGrad_BumpMap(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_BumpMap(uv, dx, dy) _BumpMap.SampleGrad(sampler_BumpMap, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MetallicTex; SamplerState sampler_WireArray_MetallicTex;
float4 WireSample_MetallicTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 4) != 0) sampled = _WireArray_MetallicTex.Sample(sampler_WireArray_MetallicTex,float3(uv,WireMaterial(piece, 8).z)); else sampled = _MetallicTex.Sample(sampler_MetallicTex,uv); return sampled; }
#define WIRE_SAMPLE_MetallicTex(uv) WireSample_MetallicTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MetallicTex(uv) _MetallicTex.Sample(sampler_MetallicTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_MetallicTex(uint piece, float2 uv, float2 dx, float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 4) != 0) sampled = _WireArray_MetallicTex.SampleGrad(sampler_WireArray_MetallicTex, float3(uv, WireMaterial(piece, 8).z), dx, dy); else sampled = _MetallicTex.SampleGrad(sampler_MetallicTex, uv, dx, dy); return sampled; }
#define WIRE_GRAD_MetallicTex(uv, dx, dy) WireGrad_MetallicTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_MetallicTex(uv, dx, dy) _MetallicTex.SampleGrad(sampler_MetallicTex, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_NoiseTex; SamplerState sampler_WireArray_NoiseTex;
float4 WireSample_NoiseTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 8) != 0) sampled = _WireArray_NoiseTex.Sample(sampler_WireArray_NoiseTex,float3(uv,WireMaterial(piece, 8).w)); else sampled = _NoiseTex.Sample(sampler_NoiseTex,uv); return sampled; }
#define WIRE_SAMPLE_NoiseTex(uv) WireSample_NoiseTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_NoiseTex(uv) _NoiseTex.Sample(sampler_NoiseTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_EmissionMap; SamplerState sampler_WireArray_EmissionMap;
float4 WireSample_EmissionMap(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 16) != 0) sampled = _WireArray_EmissionMap.Sample(sampler_WireArray_EmissionMap,float3(uv,WireMaterial(piece, 9).x)); else sampled = _EmissionMap.Sample(sampler_EmissionMap,uv); return sampled; }
#define WIRE_SAMPLE_EmissionMap(uv) WireSample_EmissionMap(i.piece,(uv))
#else
#define WIRE_SAMPLE_EmissionMap(uv) _EmissionMap.Sample(sampler_EmissionMap, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_EmissionMap(uint piece, float2 uv, float2 dx, float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 16) != 0) sampled = _WireArray_EmissionMap.SampleGrad(sampler_WireArray_EmissionMap, float3(uv, WireMaterial(piece, 9).x), dx, dy); else sampled = _EmissionMap.SampleGrad(sampler_EmissionMap, uv, dx, dy); return sampled; }
#define WIRE_GRAD_EmissionMap(uv, dx, dy) WireGrad_EmissionMap(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_EmissionMap(uv, dx, dy) _EmissionMap.SampleGrad(sampler_EmissionMap, (uv), (dx), (dy))
#endif
float _WireIsMarble;
void frag(v2f i, bool front : SV_IsFrontFace, out half4 outGBuffer0 : SV_Target0, out half4 outGBuffer1 : SV_Target1, out half4 outGBuffer2 : SV_Target2, out half4 outEmission : SV_Target3)
			{
				WirePieceInst p = _WireInst[i.piece];
				float facing = front ? 1.0 : -1.0;
				float3 wn;
				if (_TriplanarLocalPos != 0)
				{
					float4 t = i.t1.z * p.w2o[1];
					t = p.w2o[0] * i.t0.z + t;
					t = p.w2o[2] * i.t2.z + t;
					wn = (rsqrt(dot(t, t)) * t).xyz;
				}
				else wn = float3(i.t0.z, i.t1.z, i.t2.z);
				float3 worldPos = float3(i.t0.w, i.t1.w, i.t2.w);
				float3 tp = _TriplanarLocalPos != 0 ? i.local : worldPos;
				if (_TriplanarLocalPos != 0)
					tp = tp * float3(sqrt(dot(p.o2w[0].xyz, p.o2w[0].xyz)), sqrt(dot(p.o2w[1].xyz, p.o2w[1].xyz)), sqrt(dot(p.o2w[2].xyz, p.o2w[2].xyz)));
				                #ifdef WIRE_UV_INSTANCE
                float2 uv = i.uv + _WireUVOffsets[i.piece].xy;
                #else
                float2 uv = i.uv + _UVOffset.xy;
                #endif
				bool tri = _TriplanarMap != 0;
				float4 s4 = tp.yzzx * _TriplanarScale;
				float2 s2 = tp.xy * _TriplanarScale;
				s4.xy = s4.xy * -sign(wn.xy);
				float2 uvX = float2(s4.z, s4.x);
				float2 uvY = float2(s4.w, s4.y);
				float2 uvZ = float2(s2.x, sign(wn.z) * s2.y);
				float3 bw = abs(wn.xzy) * abs(wn.xzy);
				bw = bw * bw;
				float sxz = bw.y + bw.x;
				float wx = 0 < sxz ? bw.x / sxz : 0;

				// Only the reads this piece uses: three-sided mapping or plain, not both (Valheim
				// does both and throws one away). The gradients are taken out here, so the reads
				// can sit in branches and still pick the same mip levels.
				float2 gx = ddx(uv), gy = ddy(uv);
				float2 xx = ddx(uvX), xy = ddy(uvX), yx = ddx(uvY), yy = ddy(uvY), zx = ddx(uvZ), zy = ddy(uvZ);
				float3 pk;
				float4 tex;
				[branch] if (tri)
				{
					float3 nb = lerp(WIRE_GRAD_BumpMap(uvZ, zx, zy).xyw, WIRE_GRAD_BumpMap(uvX, xx, xy).xyw, wx);
					pk = lerp(nb, WIRE_GRAD_BumpMap(uvY, yx, yy).xyw, bw.z);
					float4 ab = lerp(WIRE_GRAD_MainTex(uvZ, zx, zy), WIRE_GRAD_MainTex(uvX, xx, xy), wx);
					tex = lerp(ab, WIRE_GRAD_MainTex(uvY, yx, yy), bw.z);
				}
				else
				{
					pk = WIRE_GRAD_BumpMap(uv, gx, gy).xyw;
					tex = WIRE_GRAD_MainTex(uv, gx, gy);
				}
				float2 nxy = float2(pk.z * pk.x, pk.y) * 2 - 1;
				float3 n = float3(float2(pk.z * pk.x, pk.y) * 2, sqrt(1 - saturate(dot(nxy, nxy)))) + float3(-1, -1, -1);
				n = WIRE_BumpScale * n + float3(0, 0, 1);

				float4 col = tex * WIRE_Color;
				col = col * i.color;
				float smooth = WIRE_Glossiness * dot(float3(1, 1, 1), tex.rgb) + WIRE_Glossiness;
				float metal = 0;
				[branch] if (WIRE_Metallic != 0) metal = WIRE_GRAD_MetallicTex(uv, gx, gy).x * WIRE_Metallic;
				smooth = metal * (WIRE_MetallicAlphaGloss - smooth) + smooth;
				col = metal * (col * WIRE_MetalColor - col) + col;

				if (i.t1.w < 2000 && _MoveableObject == 0)
				{
					float2 sn = (WIRE_SAMPLE_NoiseTex(worldPos.xz).xy - 0.5) * 0.003 + 0.5;
					sn = (worldPos.xz - _SkyAlphaPosition.xz) * 0.01 + sn;
					float sky = _SkyAlphaTexture.Sample(sampler_SkyAlphaTexture, sn).x;
					float dist = length(worldPos - _SkyAlphaPosition.xyz);
					float e = saturate((length(0.5 - sn) - 0.4) * 10.000001);
					float edge = 1 - (3 - 2 * e) * (e * e);
					float open = (dist - sky * 100) < 0.1 ? 1 : 1 - edge;
					if (_AddSnow != 0)
					{
						float up = dot(i.t1.xyz, n);
						float north = sqrt(dot(float2(i.t0.w, i.t2.w + 4000), float2(i.t0.w, i.t2.w + 4000)));
						float ha = saturate((i.t1.w - 90) * 0.05);
						float high = sin(atan2(i.t0.w, i.t2.w) * 20) * 100 + 12000 < north ? 1 : ha * ha * (ha * -2 + 3);
						float u = saturate((up - 0.3) * 5);
						float snow = high * (u * u * (u * -2 + 3));
						float az = i.t2.w - 4000;
						float south = sqrt(dot(float2(i.t0.w, az), float2(i.t0.w, az)));
						float ash = saturate((south - (sin(atan2(i.t0.w, az) * 20) * 100 + 11987.5)) * 0.04);
						snow = min(snow * (1 - ash), 1);
						col.rgb = open * (snow * (0.5 - col.rgb)) + col.rgb;
						if (0 < open * snow)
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
							gl = gl * _SnowGlintStrength * high * open;
							col.rgb = gl * 0.5 + col.rgb;
						}
					}
					float wet = open * _Wet * (0.7 - smooth) + smooth;
					outGBuffer1.w = 0.5 < WIRE_AddRain ? wet : smooth;
				}
				else outGBuffer1.w = smooth;

				n.z = 0.5 < WIRE_TwoSidedNormals ? facing * n.z : n.z;
				float4 em = 0;
				[branch] if (any(WIRE_EmissionColor.rgb != 0) || 0.5 < _TakingAshlandsDamage) em = WIRE_GRAD_EmissionMap(uv, gx, gy);
				float3 glow = em.a * em.rgb;
				float3 emission = glow * WIRE_EmissionColor.rgb;
				if (0.5 < _TakingAshlandsDamage)
				{
					float3 ap = _MoveableObject != 0 ? i.local : worldPos;
					float3 a = Snap(i.uv, ap * 0.5) + ap * 0.5;
					float3 b2 = _Time.y * float3(0.01, -0.154, 0.01053) + ap;
					b2 = Snap(uv, b2) + b2;
					float burn = _AshlandsWearTexture.SampleLevel(sampler_AshlandsWearTexture, a, 0).x * _AshlandsWearTexture.SampleLevel(sampler_AshlandsWearTexture, b2, 0).y;
					emission = burn * (-glow * WIRE_EmissionColor.rgb + float3(3, 0.4, 0)) + emission;
				}
				WireFadeClip(i.piece, i.pos.xy);
				clip(col.a - WIRE_Cutoff);
				float3 nw = normalize(float3(dot(i.t0.xyz, n), dot(i.t1.xyz, n), dot(i.t2.xyz, n)));
				outGBuffer1.xyz = metal * (col.rgb - 0.04) + 0.04;
				float3 diffuse = (-metal * 0.96 + 0.96) * col.rgb;
				float4 n4 = float4(nw, 1);
				float3 amb = max(float3(dot(unity_SHAr, n4), dot(unity_SHAg, n4), dot(unity_SHAb, n4)) + i.sh, 0);
				outGBuffer0 = float4(diffuse, 1);
				outGBuffer2 = float4(nw * 0.5 + 0.5, _WireIsMarble != 0 ? 1.0 / 3 : 1); // the reflections look for it
				outEmission = float4(diffuse * amb + emission, 1);
			}
			
#undef WIRE_AddRain
#undef WIRE_BumpScale
#undef WIRE_Color
#undef WIRE_Cutoff
#undef WIRE_EmissionColor
#undef WIRE_Glossiness
#undef WIRE_MetalColor
#undef WIRE_Metallic
#undef WIRE_MetallicAlphaGloss
#undef WIRE_TwoSidedNormals
#undef WIRE_SAMPLE_MainTex
#undef WIRE_GRAD_MainTex
#undef WIRE_SAMPLE_BumpMap
#undef WIRE_GRAD_BumpMap
#undef WIRE_SAMPLE_MetallicTex
#undef WIRE_GRAD_MetallicTex
#undef WIRE_SAMPLE_NoiseTex
#undef WIRE_SAMPLE_EmissionMap
#undef WIRE_GRAD_EmissionMap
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
            #pragma multi_compile_local _ WIRE_UV_INSTANCE
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_shadowcaster
			#pragma multi_compile _ WIRE_SUN_ALL WIRE_LIT_ALL
			#pragma require setrtarrayindexfromanyshader : WIRE_LIT_ALL

			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float3 wn : TEXCOORD1;
				float3 world : TEXCOORD2;
				float4 color : TEXCOORD3;
				float3 local : TEXCOORD4;
				nointerpolation uint piece : TEXCOORD5;
				WIRE_CAST_CUT
			};

			v2f vert(appdata v)
			{
				v2f o = (v2f)0;
				uint id = WireCastPiece(v.id);
				if (WireCastOff(id)) return o; // outside this sun cascade: nothing of it drawn there
				WirePieceInst p = _WireInst[id];
				float3 world0, pos; float tone;
				WireRipple(p, v.vertex, world0, pos, tone);
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				float3 w3 = pos.y * p.o2w[1].xyz;
				w3 = p.o2w[0].xyz * pos.x + w3;
				w3 = p.o2w[2].xyz * pos.z + w3;
				o.world = p.o2w[3].xyz * v.vertex.w + w3;
				float3 wn = normalize(float3(dot(v.normal, p.w2o[0].xyz), dot(v.normal, p.w2o[1].xyz), dot(v.normal, p.w2o[2].xyz)));
				float4 wp = pos.y * p.o2w[1];
				wp = p.o2w[0] * pos.x + wp;
				wp = p.o2w[2] * pos.z + wp;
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
				o.color = float4(tone, tone, tone, 1);
				o.wn = wn;
				o.local = pos;
				o.piece = id;
				return o;
			}

			Texture2D _MainTex; SamplerState sampler_MainTex;
			Texture2D _MetallicTex; SamplerState sampler_MetallicTex;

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
#else
#define WIRE_SAMPLE_MainTex(uv) _MainTex.Sample(sampler_MainTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_MainTex(uint piece, float2 uv, float2 dx, float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 1) != 0) sampled = _WireArray_MainTex.SampleGrad(sampler_WireArray_MainTex, float3(uv, WireMaterial(piece, 8).x), dx, dy); else sampled = _MainTex.SampleGrad(sampler_MainTex, uv, dx, dy); return sampled; }
#define WIRE_GRAD_MainTex(uv, dx, dy) WireGrad_MainTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_MainTex(uv, dx, dy) _MainTex.SampleGrad(sampler_MainTex, (uv), (dx), (dy))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
Texture2DArray _WireArray_MetallicTex; SamplerState sampler_WireArray_MetallicTex;
float4 WireSample_MetallicTex(uint piece,float2 uv) { float4 sampled = 0; [branch] if ((_WireTextureMask & 4) != 0) sampled = _WireArray_MetallicTex.Sample(sampler_WireArray_MetallicTex,float3(uv,WireMaterial(piece, 8).z)); else sampled = _MetallicTex.Sample(sampler_MetallicTex,uv); return sampled; }
#define WIRE_SAMPLE_MetallicTex(uv) WireSample_MetallicTex(i.piece,(uv))
#else
#define WIRE_SAMPLE_MetallicTex(uv) _MetallicTex.Sample(sampler_MetallicTex, (uv))
#endif
#ifdef WIRE_TEXTURE_ARRAYS
float4 WireGrad_MetallicTex(uint piece, float2 uv, float2 dx, float2 dy) { float4 sampled = 0; [branch] if ((_WireTextureMask & 4) != 0) sampled = _WireArray_MetallicTex.SampleGrad(sampler_WireArray_MetallicTex, float3(uv, WireMaterial(piece, 8).z), dx, dy); else sampled = _MetallicTex.SampleGrad(sampler_MetallicTex, uv, dx, dy); return sampled; }
#define WIRE_GRAD_MetallicTex(uv, dx, dy) WireGrad_MetallicTex(i.piece, (uv), (dx), (dy))
#else
#define WIRE_GRAD_MetallicTex(uv, dx, dy) _MetallicTex.SampleGrad(sampler_MetallicTex, (uv), (dx), (dy))
#endif
float4 frag(v2f i) : SV_Target
			{
				WirePieceInst p = _WireInst[i.piece];
				float3 wn;
				if (_TriplanarLocalPos != 0)
				{
					float4 t = i.wn.y * p.w2o[1];
					t = p.w2o[0] * i.wn.x + t;
					t = p.w2o[2] * i.wn.z + t;
					wn = (rsqrt(dot(t, t)) * t).xyz;
				}
				else wn = i.wn;
				float3 tp = _TriplanarLocalPos != 0 ? i.local : i.world;
				if (_TriplanarLocalPos != 0)
					tp = tp * float3(sqrt(dot(p.o2w[0].xyz, p.o2w[0].xyz)), sqrt(dot(p.o2w[1].xyz, p.o2w[1].xyz)), sqrt(dot(p.o2w[2].xyz, p.o2w[2].xyz)));
				                #ifdef WIRE_UV_INSTANCE
                float2 uv = i.uv + _WireUVOffsets[i.piece].xy;
                #else
                float2 uv = i.uv + _UVOffset.xy;
                #endif
				float4 s4 = tp.yzzx * _TriplanarScale;
				float2 s2 = tp.xy * _TriplanarScale;
				s4.xy = s4.xy * -sign(wn.xy);
				float3 bw = abs(wn.xzy) * abs(wn.xzy);
				bw = bw * bw;
				float sxz = bw.y + bw.x;
				float wx = 0 < sxz ? bw.x / sxz : 0;
				WireFadeClip(i.piece, i.pos.xy);
				// A piece with no cutoff has no holes: nothing to read, every pixel casts.
				float2 gx = ddx(uv), gy = ddy(uv);
				float2 uz = float2(s2.x, sign(wn.z) * s2.y);
				float2 zx = ddx(uz), zy = ddy(uz), xx = ddx(s4.zx), xy = ddy(s4.zx), yx = ddx(s4.wy), yy = ddy(s4.wy);
				[branch] if (WIRE_Cutoff > 0)
				{
					float a;
					[branch] if (_TriplanarMap != 0)
					{
						a = lerp(WIRE_GRAD_MainTex(uz, zx, zy).a, WIRE_GRAD_MainTex(s4.zx, xx, xy).a, wx);
						a = lerp(a, WIRE_GRAD_MainTex(s4.wy, yx, yy).a, bw.z);
					}
					else a = WIRE_GRAD_MainTex(uv, gx, gy).a;
					a = a * WIRE_Color.a;
					a = a * i.color.a;
					float metal = 0;
					[branch] if (WIRE_Metallic != 0) metal = WIRE_GRAD_MetallicTex(uv, gx, gy).x * WIRE_Metallic;
					a = metal * (a * WIRE_MetalColor.a - a) + a;
					clip(a - WIRE_Cutoff);
				}
				return 0;
			}
			
#undef WIRE_Color
#undef WIRE_Cutoff
#undef WIRE_MetalColor
#undef WIRE_Metallic
#undef WIRE_SAMPLE_MainTex
#undef WIRE_GRAD_MainTex
#undef WIRE_SAMPLE_MetallicTex
#undef WIRE_GRAD_MetallicTex
ENDCG
		}

		// Depth only, before the visible pass (Instancing.Depth): what's hidden behind a piece is then
		// never shaded. Pieces with holes or in a crossfade are left out: their pixels are decided there.
		Pass {
			Name "WIREDEPTH"
			Tags { "LightMode"="Vertex" } // for the old vertex-lit cameras only: Unity never draws it by itself, and its build keeps it
			Cull [_Cull]
			ColorMask 0
			CGPROGRAM
			#pragma target 4.5
			#pragma multi_compile_local _ WIRE_MATERIAL_TABLE
			#pragma vertex vert
			#pragma fragment frag
			float4 vert(float4 vertex : POSITION, uint sv : SV_InstanceID) : SV_POSITION
			{
				uint id = WirePiece(sv);
				#ifdef WIRE_MATERIAL_TABLE
				float cut = WireMaterial(id, 6).z;
				#else
				float cut = _Cutoff;
				#endif
				if (cut > 0 || _WireFade[id] != 0) return 0;
				WirePieceInst p = _WireInst[id];
				float3 world0, pos; float tone; float4 rel;
				WireRipple(p, vertex, world0, pos, tone);
				return WireOnScreen(p, pos, rel);
			}
			half4 frag() : SV_Target { return 0; }
			ENDCG
		}
	}
}
