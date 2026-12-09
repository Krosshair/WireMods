# Plan: cloud shadows

Status 2026-12-08: feature idea, not part of the optimization plan. BUILT 2026-12-08, see MASTER_PLAN.md status (the notes below are the old plan). Was: needs Kajetan's go.
New facts (reference mods, cloud plane transform, apply in the deferred sun pass) are in MASTER_PLAN.md B2.

## What Valheim has (from source)
- No cloud shadows: nothing in `assembly_valheim` samples clouds for lighting.
- Clouds are mesh planes: `EnvMan.m_clouds`, `m_rainClouds`, `m_rainCloudsDownside` (EnvMan.cs:96-100).
- Scroll: `m_cloudOffset += windForce * (Time.deltaTime * 0.01f)`, set as global `_CloudOffset` every frame (EnvMan.cs:319-320). Shadows can read the same global, so they move with the visible clouds for free.
- Opacity per time of day and rain alpha from EnvSetup, set on `m_clouds.material` (`_Opacity`, `_Rain`, EnvMan.cs:909-910).
- Material `world/sky/cloud_plane.mat`, shader `Custom/Clouds`: `_UVScale` 0.0002, `_Speed` 0.05, `_Opacity` 8.53, `_RainUVScale` 0.0004, `_RainSpeed` 1, `_RainOpacity` 5, plus normal/refraction maps.
- The exported `Shaders/Clouds.shader` is a stub (DummyShaderTextExporter): the real UV/opacity math is not in the export. It has to come from the compiled shader in the game files.

## Design
- In the sun's light pass (the mod already replaces deferred shading: `WireToonDeferredShading.shader`, DIRECTIONAL path), multiply the sun's atten by cloud transmittance: project the receiver along the sun direction up to the cloud plane height, then sample the cloud texture with the same UV, scale, `_CloudOffset`, opacity and rain blend the visible clouds use. One texture read per lit pixel, no CPU cost per frame beyond binding the texture and a few values when they change.
- Only shadow, never brighten. Ambient/sky stays as is.
- Rejected alternative: a Unity directional light cookie. It needs moving the light transform to scroll and can't reproduce the planes' exact mapping.

## Unknowns to settle first
1. Real `Custom/Clouds` code: extract the compiled shader from the game's shader assets and read its UV math (world-space vs mesh UV, how `_CloudOffset`, `_Speed`, `_UVScale` combine, how `_Opacity` maps texture alpha to cover).
2. Cloud plane height and whether it follows the camera: `m_clouds` transform in the main scene / EnvMan prefab.
3. How rain clouds (`m_rainClouds`) blend over the normal layer.
4. Whether other passes need it too: contact shadows (WireContactApply min-blends with the sun shadow) and forward/transparent surfaces (water, particles) that Valheim lights itself.

## Steps
1. Settle unknowns 1-3 from game files; write down the exact mapping here.
2. Shader: cloud transmittance function in a shared include; apply in the deferred sun path.
3. Config: on/off and strength (his call on defaults; strength 1 = matches visible cloud opacity).
4. Bundle build by him; his test: clear vs cloudy weather, dawn/dusk (low sun = long projection), rain.

## Cost
One texture sample per sun-lit pixel on the GPU (full screen pass already running). CPU: a few global sets when values change.
