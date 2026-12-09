// What every batched shader (WirePiece, WireRock) shares: each part's matrices from a buffer, the
// indirect draw's list of parts, and Unity's LOD crossfade.
#ifndef WIRE_BATCH_INCLUDED
#define WIRE_BATCH_INCLUDED

#include "UnityShaderVariables.cginc"

// One part: object-to-world columns, then world-to-object columns.
// w2o[3].w carries Unity's unity_WorldTransformParams.w (-1 for mirrored parts).
struct WirePieceInst { float4 o2w[4]; float4 w2o[4]; };
StructuredBuffer<WirePieceInst> _WireInst;
StructuredBuffer<uint> _WireList;

// Each draw command's startInstance is where its part list starts in _WireList.
#define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
#include "UnityIndirect.cginc"

// Unity's LOD crossfade (UnityApplyDitherCrossFade, as Valheim's LOD_FADE_CROSSFADE programs do it): the
// cull pass gives each part +-f while its LOD group fades (WirePieceCull), 0 when it doesn't. The point
// lights' cached maps draw only LOD 0 whole (_WireNoFade on their copy of the material).
StructuredBuffer<float> _WireFade;
float _WireNoFade;
sampler2D unity_DitherMask;
void WireFadeClip(uint piece, float2 vpos)
{
	if (_WireNoFade > 0.5) return;
	float f = _WireFade[piece];
	if (f == 0) return;
	float mask = tex2Dlod(unity_DitherMask, float4(vpos * 0.25, 0, 0)).a; // one texel a pixel: mip 0, as Valheim's sample picks
	clip(f - mask * (f > 0 ? 1.0 : -1.0));
}

uint WirePiece(uint id) { InitIndirectDrawArgs(0); return _WireList[GetIndirectInstanceID_Base(id)]; }

// The sun's cascades: Unity draws a batch's whole shadow list into each one, where it would leave out
// each renderer outside that cascade's square. A part outside it collapses to a point in the vertex
// shader (no triangles drawn). Only for an orthographic view (the sun's); the point lights' faces
// draw the shadow pass in perspective and keep every part.
struct WireItemBox { float3 center; uint batch; float3 extents; uint flags; float4 lodPoint; uint4 more; };
StructuredBuffer<WireItemBox> _WireItems;
#ifdef WIRE_TEXTURE_ARRAYS

uint _WireTextureMask;
#endif
#if defined(WIRE_MATERIAL_TABLE) || defined(WIRE_TEXTURE_ARRAYS)
StructuredBuffer<float4> _WireMaterialValues;
float4 WireMaterial(uint piece, uint field)
{
    return _WireMaterialValues[_WireItems[piece].more.w + field];
}
#endif
bool WireOffCascade(uint piece)
{
	float4 r3 = unity_MatrixVP[3];
	if (r3.x != 0 || r3.y != 0 || r3.z != 0 || r3.w != 1) return false;
	WireItemBox it = _WireItems[piece];
	float2 c = float2(dot(unity_MatrixVP[0].xyz, it.center) + unity_MatrixVP[0].w, dot(unity_MatrixVP[1].xyz, it.center) + unity_MatrixVP[1].w);
	float2 e = float2(dot(abs(unity_MatrixVP[0].xyz), it.extents), dot(abs(unity_MatrixVP[1].xyz), it.extents));
	return any(abs(c) - e > 1);
}

#endif
