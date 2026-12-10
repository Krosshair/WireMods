// Batched pieces into Valheim's rain and snow mask (DepthCamera): writes what its Unlit/DepthWrite
// replacement shader writes, the distance to the mask camera / 100, with the same alpha cutout.
Shader "Hidden/WireRainMask"
{
	Properties
	{
		_MainTex ("Texture", 2D) = "white" {}
		_MainTex_ST ("MainTex_ST", Vector) = (1,1,0,0)
		_Cutoff ("Alpha Cutoff", Float) = 0
		_WireNoClip ("No cutout", Float) = 0
	}
	SubShader
	{
		Pass
		{
			Cull Off
			CGPROGRAM
			#pragma target 4.5
			#pragma multi_compile_local _ WIRE_MATERIAL_TABLE
			#pragma multi_compile_local _ WIRE_TEXTURE_ARRAYS
			#pragma vertex vert
			#pragma fragment frag
			#include "UnityCG.cginc"
			#include "WireBatch.cginc"

			float4 _MainTex_ST;
			float _Cutoff, _WireNoClip;
			Texture2D _MainTex; SamplerState sampler_MainTex;
			#ifdef WIRE_TEXTURE_ARRAYS
			Texture2DArray _WireArray_MainTex; SamplerState sampler_WireArray_MainTex;
			#endif

			struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
			struct v2f {
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float3 view : TEXCOORD1;
				nointerpolation uint piece : TEXCOORD2;
				nointerpolation float side : TEXCOORD3; // -1 for a mirrored part
			};

			v2f vert(appdata v)
			{
				v2f o;
				uint id = WirePiece(v.id);
				WirePieceInst p = _WireInst[id];
				float4 wp = p.o2w[0] * v.vertex.x + p.o2w[1] * v.vertex.y + p.o2w[2] * v.vertex.z + p.o2w[3];
				o.pos = mul(UNITY_MATRIX_VP, wp);
				o.view = mul(UNITY_MATRIX_V, wp).xyz;
				o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
				o.piece = id;
				o.side = p.w2o[3].w;
				return o;
			}

			float4 frag(v2f i, bool front : SV_IsFrontFace) : SV_Target
			{
				// back faces left out, as Valheim's mask shader does; a mirrored part's winding is reversed
				if (front != (i.side >= 0)) discard;
				if (_WireNoClip < 0.5)
				{
					float cutoff = _Cutoff;
					#ifdef WIRE_MATERIAL_TABLE
					cutoff = WireMaterial(i.piece, 6).z;
					#endif
					float a;
					#ifdef WIRE_TEXTURE_ARRAYS
					[branch] if ((_WireTextureMask & 1) != 0)
						a = _WireArray_MainTex.Sample(sampler_WireArray_MainTex, float3(i.uv, WireMaterial(i.piece, 8).x)).a;
					else
					#endif
						a = _MainTex.Sample(sampler_MainTex, i.uv).a;
					clip(a - cutoff);
				}
				return float4(length(i.view) * 0.01, 0, 0, 0);
			}
			ENDCG
		}
	}
}
