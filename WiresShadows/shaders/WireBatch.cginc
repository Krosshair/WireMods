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

// The shadow passes' place on the map. Unity's own draws: the view it has set. The sun's instanced
// draw (Instancing.Sun) fills all its cascades at once: each entry of the list names a part and, in
// its top two bits, the cascade it goes into, whose matrix, bias and square of the atlas are here.
// A point light's does the same with the six sides of its cube, in the top three bits.
#if defined(WIRE_SUN_ALL) || defined(WIRE_LIT_ALL)
#ifdef WIRE_LIT_ALL
#define WIRE_MAP_SHIFT 29
#else
#define WIRE_MAP_SHIFT 30
#endif
StructuredBuffer<uint> _WireSunMaps; // WireSunProjection, 28 words a cascade or side
float _WireSunView;                  // the viewport the draw runs in, in texels
static uint s_wireMap;
float WireSunWord(uint i) { return asfloat(_WireSunMaps[s_wireMap * 28 + i]); }
float4 WireSunRow(uint i) { return float4(WireSunWord(i), WireSunWord(i + 1), WireSunWord(i + 2), WireSunWord(i + 3)); }
uint WireCastPiece(uint id)
{
	uint entry = WirePiece(id);
	s_wireMap = entry >> WIRE_MAP_SHIFT;
	return entry & ((1u << WIRE_MAP_SHIFT) - 1);
}
bool WireCastOff(uint piece) { return false; } // the list holds only what lands on its map
#define WIRE_CAST_BIAS WireSunRow(19)
float4 WireCastClip(float4 wp)
{
	return float4(dot(WireSunRow(1), wp), dot(WireSunRow(5), wp), dot(WireSunRow(9), wp), dot(WireSunRow(13), wp));
}
// from the cascade's own clip space into its square of the atlas, cut at the square's edges
float4 WireCastPlace(float4 c, out float4 cut)
{
	cut = float4(1 + c.x, 1 - c.x, 1 + c.y, 1 - c.y);
	float4 at = WireSunRow(23);
	float2 size = round(2 / float2(WireSunWord(17), WireSunWord(18)));
	float2 corner = round(at.xy - float2(at.z + 1, 1 - at.w) * 0.5 * size);
	float2 texel = corner + float2(c.x + 1, 1 - c.y) * 0.5 * size;
	return float4(texel.x / _WireSunView * 2 - 1, 1 - texel.y / _WireSunView * 2, c.zw);
}
#ifdef WIRE_LIT_ALL
#define WIRE_CAST_CUT uint side : SV_RenderTargetArrayIndex;
#define WIRE_CAST_PLACE(o, c) o.pos = c; o.side = s_wireMap
#else
#define WIRE_CAST_CUT float4 cut : SV_ClipDistance0;
#define WIRE_CAST_PLACE(o, c) o.pos = WireCastPlace(c, o.cut)
#endif
#else
uint WireCastPiece(uint id) { return WirePiece(id); }
bool WireCastOff(uint piece) { return WireOffCascade(piece); }
#define WIRE_CAST_BIAS unity_LightShadowBias
float4 WireCastClip(float4 wp) { return mul(unity_MatrixVP, wp); }
#define WIRE_CAST_CUT
#define WIRE_CAST_PLACE(o, c) o.pos = c
#endif

#endif
