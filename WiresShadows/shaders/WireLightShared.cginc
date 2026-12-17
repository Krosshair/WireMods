// Wire's Shadows: what every point light's lighting shares, for Unity's own per-light pass
// (WireToonDeferredShading) and the tiled one that lights many at once (WireTiledLights): the
// G-buffer, the cached and moving shadow maps, and Valheim's toon ramp.
#ifndef WIRE_LIGHT_SHARED
#define WIRE_LIGHT_SHARED

// Where the camera is, for the specular: Unity's own, unless the includer has its own (the tiled
// pass runs outside Unity's light pass and passes the camera itself).
#ifndef WIRE_EYE
#define WIRE_EYE _WorldSpaceCameraPos
#endif

float4x4 _WireInvRelativeVP;
float4 _WireReceiverEye;

// Reconstruct in camera-relative coordinates before subtracting the light origin.
float3 WireReconstructReceiver(float2 uv, float rawDepth)
{
    #if defined(UNITY_REVERSED_Z)
        float ndcDepth = rawDepth;
    #else
        float ndcDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
    #endif
    float4 h = mul(_WireInvRelativeVP, float4(uv * 2.0 - 1.0, ndcDepth, 1.0));
    return h.xyz / h.w;
}

// Which way the surface at a pixel really faces (the triangle, not the normal map), from the depth
// buffer. On each screen axis the neighbour whose depth is nearer this pixel's is used, so an edge
// against something else doesn't tilt it. p: the pixel's camera-relative position; px: one pixel
// in uv; side: the raw depths left, right, below and above.
float3 WireFaceNormal(float2 uv, float2 px, float rawDepth, float3 p, float4 side)
{
    float4 gap = abs(side - rawDepth);
    // past the screen's edge there is no neighbour
    if (uv.x - px.x < 0) gap.x = 2;
    if (uv.x + px.x > 1) gap.y = 2;
    if (uv.y - px.y < 0) gap.z = 2;
    if (uv.y + px.y > 1) gap.w = 2;
    float sx = gap.x < gap.y ? -1 : 1, sy = gap.z < gap.w ? -1 : 1;
    float3 dx = (WireReconstructReceiver(uv + float2(sx * px.x, 0), sx < 0 ? side.x : side.y) - p) * sx;
    float3 dy = (WireReconstructReceiver(uv + float2(0, sy * px.y), sy < 0 ? side.z : side.w) - p) * sy;
    float3 n = cross(dx, dy);
    n *= rsqrt(max(dot(n, n), 1e-30));
    return dot(n, p) > 0 ? -n : n; // a visible surface faces the camera
}
// The four neighbours' raw depths for it, for an includer with _CameraDepthTexture.
#define WIRE_SIDE_DEPTHS(uv, px) float4( \
    SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4((uv) - float2((px).x, 0), 0, 0)), \
    SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4((uv) + float2((px).x, 0), 0, 0)), \
    SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4((uv) - float2(0, (px).y), 0, 0)), \
    SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4((uv) + float2(0, (px).y), 0, 0)))

sampler2D _CameraGBufferTexture0;
sampler2D _CameraGBufferTexture1;
sampler2D _CameraGBufferTexture2;

// Each slotted light: where its map was rendered from and how strong (w), where it is now.
float4 _WireShadowLights[96]; // xyz: where the map was rendered from, w: shadow strength
float4 _WireLightNow[96];     // where each slotted light is this frame
float _WireShadowCount;
float _WireNearCount;
float _WireDynRes;
// One comparison sampler for every depth map here (Unity's inline sampler: bilinear,
// clamped, depth compare): a pixel shader has 16 sampler slots and one per map went past them.
SamplerComparisonState sampler_linear_clamp_compare;
float _WireNativeInvRanges[96];
// Sized maps (the mod's Tiers): each light's cached map sits in one of four pools, by
// the size it needs on screen (full, half, quarter, eighth); slot ->
// pool and cube.
float _WireMapTier[96];
float _WireMapCube[96];
float4 _WireTierRes;
TextureCubeArray<float> _WireTier0;
TextureCubeArray<float> _WireTier1;
TextureCubeArray<float> _WireTier2;
TextureCubeArray<float> _WireTier3;

// Logical shadow-light slot -> physical moving cube index.
float _WireDynPhysicalSlot[96];
// Comparison-depth projection for only refreshed moving-caster
// faces. The cubemap's untouched faces remain cached indefinitely.
TextureCubeArray<float> _WireNativeMovingNearMaps;
TextureCubeArray<float> _WireNativeMovingFarMaps;
float _WireNativeMovingActive[96];
float _WireNativeMovingInvRanges[96];

// Maps 0 to 3: the cached sizes; 4 and 5: the near and distant moving maps.
float WireTierTap(int tier, float3 d, float cube, float compare)
{
    float4 c = float4(d, cube);
    if (tier == 0) return _WireTier0.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
    if (tier == 1) return _WireTier1.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
    if (tier == 2) return _WireTier2.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
    if (tier == 3) return _WireTier3.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
    if (tier == 4) return _WireNativeMovingNearMaps.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
    return _WireNativeMovingFarMaps.SampleCmpLevelZero(sampler_linear_clamp_compare, c, compare);
}

// One shadow map read, to look like Unity's soft point shadow (what Valheim draws): its four
// comparisons 1/128 m out along the diagonals, so each leaves its own faint copy of the edge
// around the shadow. A comparison off the point's own ray tests against this surface's plane
// there (only ever nearer), or a grazing floor shades itself: the maps' slope bias only covers a
// texel or so.
// First the point is moved off its surface along the smooth normal, one texel times the sine of the
// light's angle from it: nothing head on, a whole texel where the light only grazes, where a texel
// stretches over centimetres of surface and neighbouring facets shaded each other in stripes. The
// smooth normal doesn't jump at a facet's edge (the facet's own left hard slivers).
// Then FINAL FANTASY XVI's oriented depth bias (S. Fatnassi, 2023, section 4.2, listing 7): 2 mm
// toward the light when the surface faces it, away when it doesn't, in depth along the cube face's
// axis.
float WireFour(int map, float cube, float3 a, float3 b, float3 c, float3 d, float4 compare)
{
    #if defined(WIRE_TILED_TIER_BRANCH)
#define WIRE_FOUR_TAPS(T) (0.25 * (T.SampleCmpLevelZero(sampler_linear_clamp_compare, float4(a, cube), compare.x) + T.SampleCmpLevelZero(sampler_linear_clamp_compare, float4(b, cube), compare.y) + T.SampleCmpLevelZero(sampler_linear_clamp_compare, float4(c, cube), compare.z) + T.SampleCmpLevelZero(sampler_linear_clamp_compare, float4(d, cube), compare.w)))
    [branch] if (map == 0) return WIRE_FOUR_TAPS(_WireTier0);
    else if (map == 1) return WIRE_FOUR_TAPS(_WireTier1);
    else if (map == 2) return WIRE_FOUR_TAPS(_WireTier2);
    else if (map == 3) return WIRE_FOUR_TAPS(_WireTier3);
    else if (map == 4) return WIRE_FOUR_TAPS(_WireNativeMovingNearMaps);
    else return WIRE_FOUR_TAPS(_WireNativeMovingFarMaps);
#undef WIRE_FOUR_TAPS
    #else
    return 0.25 * (WireTierTap(map, a, cube, compare.x) + WireTierTap(map, b, cube, compare.y) +
                   WireTierTap(map, c, cube, compare.z) + WireTierTap(map, d, cube, compare.w));
    #endif
}

// How much nearer the surface's plane is along q than along onFace (1 where it isn't).
float WirePlaneRatio(float3 q, float3 onFace, float3 faceNormal)
{
    float along = dot(faceNormal, q) / dot(faceNormal, onFace);
    return along > 0 ? min(1, length(q) / (length(onFace) * max(along, 1e-5))) : 1;
}

// The four comparisons' values: dist is the point's own, as a share of the map's range.
float4 WireAlong(float dist, float3 a, float3 b, float3 c, float3 d, float3 onFace, float3 faceNormal)
{
    float4 compare = saturate(dist * float4(WirePlaneRatio(a, onFace, faceNormal), WirePlaneRatio(b, onFace, faceNormal),
                                            WirePlaneRatio(c, onFace, faceNormal), WirePlaneRatio(d, onFace, faceNormal)));
    #if defined(UNITY_REVERSED_Z)
        compare = 1.0 - compare;
    #endif
    return compare;
}

float WireFiltered(int map, float cube, float res, float invRange, float3 v, float3 normal, float3 faceNormal)
{
    float3 a = abs(v);
    float m = max(max(a.x, a.y), a.z);
    float facing = dot(normal, v) / length(v); // v runs from the light to the point
    // a texel is 2 / res of the distance along the face's axis
    v += (facing < 0 ? normal : -normal) * (2 * m / res * sqrt(saturate(1 - facing * facing)));
    a = abs(v);
    m = max(max(a.x, a.y), a.z);
    float3 onFace = v / m;
    float bias = dot(faceNormal, v) < 0 ? -0.002 : 0.002;
    // onFace is 1 long along its face's axis: length(v) / m is what 2 mm of face depth is along the ray
    float dist = (length(v) + bias * length(v) / m) * invRange;
    float k = 1 / (128 * m); // Unity's 1/128 m, on the face
    float3 q0 = onFace + float3(k, k, k), q1 = onFace + float3(-k, -k, k),
           q2 = onFace + float3(-k, k, -k), q3 = onFace + float3(k, -k, -k);
    return WireFour(map, cube, q0, q1, q2, q3, WireAlong(dist, q0, q1, q2, q3, onFace, faceNormal));
}

#if defined(SHADOWS_CUBE)
// Lights the mod leaves to Unity (a torch in a hand, a lantern on a ship): Unity draws their cube map each
// frame, read here the way the mod reads its own (WireFiltered): the point moved off its surface along the
// smooth normal, 2 mm oriented bias, Unity's four comparisons. Unity's map holds no slope bias,
// so the one the mod's maps hold (WireShadowFrontBack, Biased) is undone on the receiver's side instead,
// worked out from the receiving surface's plane: it is the surface that would shade itself.
float WireUnityCube(float3 v, float3 normal, float3 faceNormal)
{
    uint size, sizeH;
    _ShadowMapTexture.GetDimensions(size, sizeH);
    float res = size;
    float3 a = abs(v);
    float m = max(max(a.x, a.y), a.z);
    float plane = dot(faceNormal, v); // the receiving plane: faceNormal . p = plane
    float facing = dot(normal, v) / length(v);
    v += (facing < 0 ? normal : -normal) * (2 * m / res * sqrt(saturate(1 - facing * facing)));
    a = abs(v);
    m = max(max(a.x, a.y), a.z);
    float3 onFace = v / m, u, w;
    if (a.x >= m) { u = float3(0, 1, 0); w = float3(0, 0, 1); }
    else if (a.y >= m) { u = float3(1, 0, 0); w = float3(0, 0, 1); }
    else { u = float3(1, 0, 0); w = float3(0, 1, 0); }
    float axial = m + (plane < 0 ? -0.002 : 0.002);
    // Biased(): distance / (1 - slope * z) + longer, both per texel (2 / res of the face). On the plane 1 / z
    // steps by (|N.u| + |N.w|) * 2 / res / |plane|, a ray's length over its depth by (|s| + |t|) / len.
    // Lit where the map's distance reaches (receiver - longer) * (1 - slope * z).
    float texel = 2 / res;
    float len = length(onFace);
    float slope = 1.5 * (abs(dot(faceNormal, u)) + abs(dot(faceNormal, w))) * texel / max(abs(plane), 1e-5);
    float longer = 1.5 * axial * (abs(dot(onFace, u)) + abs(dot(onFace, w))) / len * texel;
    axial = max(axial * len - longer, 1e-4) * max(1 - slope * axial, 1e-4) / len;
    float k = 1 / (128 * m);
    float3 q0 = onFace + float3(k, k, k), q1 = onFace + float3(-k, -k, k),
           q2 = onFace + float3(-k, k, -k), q3 = onFace + float3(k, -k, -k);
    float4 ratio = float4(WirePlaneRatio(q0, onFace, faceNormal), WirePlaneRatio(q1, onFace, faceNormal),
                          WirePlaneRatio(q2, onFace, faceNormal), WirePlaneRatio(q3, onFace, faceNormal));
    float4 lit;
    #if defined(SHADOWS_CUBE_IN_DEPTH_TEX)
        float4 compare = -_LightProjectionParams.x + _LightProjectionParams.y / max(axial * ratio, 1e-5);
        #if defined(UNITY_REVERSED_Z)
            compare = 1.0 - compare;
        #endif
        lit.x = UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(q0, compare.x));
        lit.y = UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(q1, compare.y));
        lit.z = UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(q2, compare.z));
        lit.w = UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(q3, compare.w));
    #else
        // the map holds the distance (length * _LightPositionRange.w), read point by point
        float4 compare = axial * len * _LightPositionRange.w * ratio;
        lit.x = SampleCubeDistance(q0) >= compare.x;
        lit.y = SampleCubeDistance(q1) >= compare.y;
        lit.z = SampleCubeDistance(q2) >= compare.z;
        lit.w = SampleCubeDistance(q3) >= compare.w;
    #endif
    return lerp(_LightShadowData.r, 1.0, dot(lit, 0.25));
}
#endif

float WireTierStatic(float3 v, float3 normal, float3 faceNormal, int slot)
{
    int tier = (int)_WireMapTier[slot];
    return WireFiltered(tier, _WireMapCube[slot], _WireTierRes[tier], _WireNativeInvRanges[slot], v, normal, faceNormal);
}

// Moving casters: a depth map per slot (one of a pool, _WireDynPhysicalSlot), near or
// distant pool like the slot; _WireDynActive is 1 while it's in use.
float _WireDynActive[96];
// Which faces of each moving map hold anything (bits +X -X +Y -Y +Z -Z); the rest are empty.
float _WireDynFaceMask[96];

// The faces any shadow tap round direction v can land on: every tap is within e of v on
// each axis, and a point is on an axis's face only if that axis is the largest. So an axis
// counts if it can reach the largest within e, on the signs it can have within e.
uint WireFacesNear(float3 v, float e)
{
    float3 a = abs(v);
    float m = max(max(a.x, a.y), a.z) - e;
    uint bits = 0;
    if (a.x + e >= m) bits |= (v.x + e > 0 ? 1u : 0u) | (v.x - e < 0 ? 2u : 0u);
    if (a.y + e >= m) bits |= (v.y + e > 0 ? 4u : 0u) | (v.y - e < 0 ? 8u : 0u);
    if (a.z + e >= m) bits |= (v.z + e > 0 ? 16u : 0u) | (v.z - e < 0 ? 32u : 0u);
    return bits;
}
// Static and moving depth use the exact SAME origin as the last
// completed real-geometry shadow capture. No UV rotation,
// virtual lookup offset, or per-receiver displacement estimates.
// Static shadow geometry is captured from each firelight's
// resting origin. Flame intensity still flickers in vanilla, but
// flame position and shadows do not wobble. Dynamic casters
// retain their own physically meaningful animation.
float3 WireLightRelative(float3 cameraRelative, float3 lightPosition)
{
    // Subtract the origins before adding the reconstructed local position.
    precise float3 eyeToLight = WIRE_EYE - lightPosition;
    precise float3 relative = cameraRelative + eyeToLight;
    return relative;
}

float WireCachedShadow(int slot, float3 cameraRelative, float3 normal, float3 faceNormal, float3 lightPos)
{
    float3 center = _WireShadowLights[slot].xyz;
    bool isNear = slot < (int)_WireNearCount;
    float3 v = WireLightRelative(cameraRelative, center);
    int dyn = _WireDynActive[slot] > 0.5
        ? (int)_WireDynPhysicalSlot[slot] : -1;
    float staticLit = 1.0;
    if (_WireMapTier[slot] >= 0)
        staticLit = WireTierStatic(v, normal, faceNormal, slot);
    // Fire maps always use their stable center. Actual moving
    // NON-fire sources (where supported) continue to use
    // their live position for dynamically rendered casters.
#if defined(WIRE_TILED_PIXEL_PREP)
    float dynamicLit = 1.0;
    // Comparison taps are bounded [0,1]. A fully blocked static map
    // makes the moving-map product exactly zero. The smooth modes retain
    // their previous path: the extra branch was mixed in those tests.
#if !defined(WIRE_SMOOTH_POINT) && !defined(WIRE_SMOOTH_ALL)
    [branch] if (staticLit != 0.0 && dyn >= 0 && _WireNativeMovingActive[slot] > 0.5)
#else
    [branch] if (dyn >= 0 && _WireNativeMovingActive[slot] > 0.5)
#endif
    {
        float useLiveMovingOrigin = 1.0 - _WireLightNow[slot].w;
        float3 vd = WireLightRelative(cameraRelative, lerp(center, lightPos, useLiveMovingOrigin));
        float rd = length(vd);
        if ((WireFacesNear(vd, 5.0 * rd / _WireDynRes + 1.0 / 128) & (uint)_WireDynFaceMask[slot]) != 0)
            dynamicLit = WireFiltered(isNear ? 4 : 5, dyn, _WireDynRes, _WireNativeMovingInvRanges[slot], vd, normal, faceNormal);
    }
#else
    float useLiveMovingOrigin = 1.0 - _WireLightNow[slot].w;
    float3 vd = WireLightRelative(cameraRelative, lerp(center, lightPos, useLiveMovingOrigin));
    float rd = length(vd);
    float dynamicLit = 1.0;
    // Only where something moving is in the map: an empty face reads as lit anyway.
    // The offset and the filter reach up to two and a half texels and 1/128 m to a side.
    if (dyn >= 0 && _WireNativeMovingActive[slot] > 0.5 && (WireFacesNear(vd, 5.0 * rd / _WireDynRes + 1.0 / 128) & (uint)_WireDynFaceMask[slot]) != 0)
        dynamicLit = WireFiltered(isNear ? 4 : 5, dyn, _WireDynRes, _WireNativeMovingInvRanges[slot], vd, normal, faceNormal);
#endif
    return lerp(1, staticLit * dynamicLit, _WireShadowLights[slot].w);
}

#if defined(WIRE_SMOOTH_ALL) || (defined(WIRE_SMOOTH_POINT) && !defined(DIRECTIONAL) && !defined(DIRECTIONAL_COOKIE))
    #define WIRE_SMOOTH 1
#endif

// 1: Burley's diffuse instead of Lambert (the mod's "Diffuse lighting" setting, set once when it changes).
float _WireBurley;
// How much of the light's source this pixel sees, for the specular: a glint is a mirror image of
// the source, so there's none where it's hidden. Set for the sun, whose shadows let some light by.
static float wireSourceSeen = 1;

// The stepped ramp: bands at N.L = 0, .2, .4, .6, .8, .9.
// Smooth: a straight line through each band's middle, so the
// average brightness stays the same.
float ToonRamp(float nl)
{
#ifdef WIRE_SMOOTH
    return 1.1 * (saturate(nl) + max(0, nl - 0.8));
#else
#if defined(WIRE_TILED_PIXEL_PREP)
    // The earlier transitions are fully saturated and later transitions
    // have not started. Evaluate only the active one.
    float v;
    [branch] if (nl < 0.2) v = 0.1 * smoothstep(0, 1, min(1, 20 * nl));
    else if (nl < 0.4) v = lerp(0.1, 0.3, smoothstep(0, 1, saturate(20 * (nl - 0.2))));
    else if (nl < 0.6) v = lerp(0.3, 0.5, smoothstep(0, 1, saturate(20 * (nl - 0.4))));
    else if (nl < 0.8) v = lerp(0.5, 0.7, smoothstep(0, 1, saturate(20 * (nl - 0.6))));
    else if (nl < 0.9) v = lerp(0.7, 0.9, smoothstep(0, 1, saturate(20 * (nl - 0.8))));
    else v = lerp(0.9, 1.1, smoothstep(0, 1, saturate(20 * (nl - 0.9))));
    return 1.1 * v;
#else
    float v = lerp(0.1 * smoothstep(0, 1, min(1, 20 * nl)), 0.3, smoothstep(0, 1, saturate(20 * (nl - 0.2))));
    v = lerp(v, 0.5, smoothstep(0, 1, saturate(20 * (nl - 0.4))));
    v = lerp(v, 0.7, smoothstep(0, 1, saturate(20 * (nl - 0.6))));
    v = lerp(v, 0.9, smoothstep(0, 1, saturate(20 * (nl - 0.8))));
    v = lerp(v, 1.1, smoothstep(0, 1, saturate(20 * (nl - 0.9))));
    return 1.1 * v;
#endif
#endif
}

// One point light on one pixel: Valheim's specular and toon ramp, with the cached shadow where the
// light faces the surface. g0, g1 and the normal from the G-buffer (read once by the caller),
// faceNormal from WireFaceNormal; atten
// is the light's falloff here, lightColor what Unity calls _LightColor.
#if defined(WIRE_TILED_PIXEL_PREP)
float3 WireShadePrepared(half4 g0, half4 g1, float3 normal, float3 faceNormal, float3 cameraRelative, float3 lightDir, float atten, float3 lightColor, int slot, float3 lightPos, float3 eyeVec, float perceptualRoughness, float roughness, float a2, float nv, float v5)
{

    float3 h = -eyeVec + lightDir;
    h = h * rsqrt(max(0.001, dot(h, h)));

    float lh = saturate(dot(lightDir, h));
    float nh = saturate(dot(normal, h));
    float nl = saturate(dot(normal, lightDir));

    // Shadow only where the light actually reaches: in range, facing it.
    if (slot >= 0 && atten > 0.0001 && nl > 0)
        atten *= WireCachedShadow(slot, cameraRelative, normal, faceNormal, lightPos);


    float d = nh * nh * (a2 - 1) + 1.00001;
    float spec = a2 / (4 * d * d * max(0.1, lh * lh) * (roughness + 0.5));

    // Burley's diffuse (Disney 2012, as Unity's own Standard shader has it: DisneyDiffuse in
    // UnityStandardBRDF.cginc). Rough surfaces light up a little when lit from behind you
    // (retro-reflection), smooth ones darken a little at the edges (diffuse Fresnel). Lit straight
    // on it's 1, the same as Lambert. Off (_WireBurley 0): the game's Lambert.
    float diffuse = 1;
    if (_WireBurley > 0.5)
    {

        float fd90 = 0.5 + 2 * lh * lh * perceptualRoughness;
        float l5 = 1 - nl;
        l5 = l5 * l5 * l5 * l5 * l5;

        diffuse = (1 + (fd90 - 1) * l5) * (1 + (fd90 - 1) * v5);
    }

    float3 color = (spec * g1.rgb + g0.rgb * diffuse) * (lightColor * atten);
    return color * ToonRamp(nl);
}

#else
float3 WireShade(half4 g0, half4 g1, float3 normal, float3 faceNormal, float3 cameraRelative, float3 lightDir, float atten, float3 lightColor, int slot, float3 lightPos)
{
    float3 eyeVec = normalize(cameraRelative);
    float3 h = -eyeVec + lightDir;
    h = h * rsqrt(max(0.001, dot(h, h)));

    float lh = saturate(dot(lightDir, h));
    float nh = saturate(dot(normal, h));
    float nl = saturate(dot(normal, lightDir));

    // Shadow only where the light actually reaches: in range, facing it.
    if (slot >= 0 && atten > 0.0001 && nl > 0)
        atten *= WireCachedShadow(slot, cameraRelative, normal, faceNormal, lightPos);

    float perceptualRoughness = 1 - g1.a;
    float roughness = perceptualRoughness * perceptualRoughness;
    float a2 = roughness * roughness;
    float d = nh * nh * (a2 - 1) + 1.00001;
    float spec = a2 / (4 * d * d * max(0.1, lh * lh) * (roughness + 0.5));

    // Burley's diffuse (Disney 2012, as Unity's own Standard shader has it: DisneyDiffuse in
    // UnityStandardBRDF.cginc). Rough surfaces light up a little when lit from behind you
    // (retro-reflection), smooth ones darken a little at the edges (diffuse Fresnel). Lit straight
    // on it's 1, the same as Lambert. Off (_WireBurley 0): the game's Lambert.
    float diffuse = 1;
    if (_WireBurley > 0.5)
    {
        float nv = saturate(dot(normal, -eyeVec));
        float fd90 = 0.5 + 2 * lh * lh * perceptualRoughness;
        float l5 = 1 - nl, v5 = 1 - nv;
        l5 = l5 * l5 * l5 * l5 * l5;
        v5 = v5 * v5 * v5 * v5 * v5;
        diffuse = (1 + (fd90 - 1) * l5) * (1 + (fd90 - 1) * v5);
    }

    float3 color = (spec * wireSourceSeen * g1.rgb + g0.rgb * diffuse) * (lightColor * atten);
    return color * ToonRamp(nl);
}

#endif
// The lights the tiled pass draws (WireTiledLights): where each one is (xyz) and 1 / range² (w).
// Unity still draws its own pass for each of them, collapsed to nothing in the vertex shader.
StructuredBuffer<float4> _WireTiledPos;
float _WireTiledCount;

bool WireIsTiled(float3 lightPos)
{
    int n = (int)_WireTiledCount;
    [loop]
    for (int i = 0; i < n; i++)
    {
        float3 o = _WireTiledPos[i].xyz - lightPos;
        if (dot(o, o) < 1e-5) return true;
    }
    return false;
}

#endif
