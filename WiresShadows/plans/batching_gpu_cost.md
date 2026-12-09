# GPU cost of the 0.8.2 batching shaders (2026-12-09, offline, WireLive copy)

Question: is WireCreature / WireRug / WireTwoSided slower on the GPU than Valheim's own draws, and what does a bigger item count cost the per-frame cull?

## Method
- Unity project copy `%LOCALAPPDATA%\Temp\WireLive_gpucost`, test `Assets\Editor\WireGpuCost.cs` (copy in the notes folder). Shaders and `WirePieceCull.compute` copied from the checkout `shaders\` (0.8.2 working tree).
- RTX 4090, D3D11, 3440x1440 camera, deferred, shadows off, sun only. GPU timestamps (CustomSampler with GPU data) from BeforeGBuffer to AfterGBuffer, so only the G-buffer pass. An empty-scene run (0.002 ms) is subtracted. Per case: 6 runs, each the median of 16 frames after 6 warm-up frames; table shows min / median / max over the runs.
- Valheim side: real bundle prefabs, their original materials, normal renderers (one draw per renderer part, Unity culls and sorts). Ours: same parts, `RenderMeshIndirect` with the packed shader, one indirect draw per (mesh, submesh, material), as the parity tests do. Same camera, same pixels covered (checked: identical share of lit pixels in both, screenshots in `WireLive_gpucost\out`).
- Camera 28 degrees down, pulled back until the whole grid is in view.

## Shaders (GPU ms, G-buffer pass, lower is better)
| Case | Valheim draws / ours | Valheim min / median / max | Ours min / median / max | Ours vs Valheim |
|---|---|---|---|---|
| Food + mead, 40 items (80 parts, 60k tris, 21% px), table + texture arrays | 80 / 17 | 0.074 / 0.074 / 0.075 | 0.037 / 0.037 / 0.037 | 0.50x |
| same, no table (own material uniforms) | 80 / 17 | 0.075 / 0.229 / 0.253 | 0.036 / 0.111 / 0.126 | 0.48x |
| Food + mead, 400 items (800 parts, 609k tris, 29% px), table + arrays | 800 / 17 | 0.574 / 0.630 / 0.664 | 0.259 / 0.287 / 0.307 | 0.45x |
| same, no table | 800 / 17 | 0.471 / 0.513 / 0.721 | 0.331 / 0.340 / 0.351 | 0.66x |
| Rugs, 10 (20 parts, 23% px) | 20 / 14 | 0.190 / 0.214 / 0.266 | 0.139 / 0.145 / 0.156 | 0.68x |
| Rugs, 100 (200 parts, 6% px) | 200 / 14 | 0.087 / 0.103 / 0.119 | 0.044 / 0.055 / 0.061 | 0.53x |
| Fire pits/braziers/oven, 15 (29 parts, 2% px) | 29 / 4 | 0.027 / 0.028 / 0.057 | 0.012 / 0.013 / 0.019 | 0.46x |
| Same, 150 (285 parts, 2% px) | 285 / 4 | 0.032 / 0.032 / 0.033 | 0.013 / 0.013 / 0.015 | 0.41x |

Food/mead set: 8 cooked foods and 10 meads, cycled. Rugs: the 10 vanilla rugs/carpets. Fire group: fire_pit, fire_pit_haldor, 3 vanilla braziers floor/ceiling, 3 kit braziers, oven (cutout parts only). Medians in the "no table" food rows jump with the GPU's clock steps (min equals the table row); read the min column for the cost and the spread as noise.

Result: no new shader is slower than Valheim's draw in any case measured. Ours is 0.4x to 0.7x of Valheim's GPU time. The gap follows the draw count (80 draws to 17, 800 to 17), so it is mostly saved per-draw front-end work, not cheaper pixels.

## Per-frame cull (`WirePieceCull.compute`: Cull, CompactTiles, CompactPack; GPU ms, 6 runs, min / median / max)
Items: 64 bytes each, half with a LOD group, all casting. Depth pyramid 1720x720, 11 levels, random depths so about 2/3 of the on-screen boxes are not hidden. "Spread": boxes in a 120 m disc around the camera (about a fifth on screen). "All in view": every box inside the frustum (worst case).

| Items | Layout | Hi-Z | Shown | Min / median / max |
|---|---|---|---|---|
| 4.8k | spread, 400 equal batches | on | 808 | 0.038 / 0.040 / 0.040 |
| 20k | spread, 400 equal batches | on | 3175 | 0.046 / 0.049 / 0.166 |
| 50k | spread, 400 equal batches | on | 8305 | 0.036 / 0.119 / 0.122 |
| 50k | spread, 400 equal batches | off | 10253 | 0.031 / 0.031 / 0.116 |
| 4.7k / 20k / 50k | spread, 40 big batches hold 80% | on | 759 / 3166 / 8194 | 0.034 / 0.040 / 0.057 (min) |
| 4.8k | all in view, 400 equal | on | 3178 | 0.049 / 0.052 / 0.053 |
| 20k | all in view, 400 equal | on | 13275 | 0.058 / 0.060 / 0.063 |
| 50k | all in view, 400 equal | on | 33323 | 0.077 / 0.078 / 0.079 |
| 50k | all in view, 400 equal | off | 33323 | 0.064 / 0.064 / 0.065 |
| 50k | all in view, 40 big batches | on | 32914 | 0.045 / 0.045 / 0.045 |

Result: the cull is 0.03 to 0.08 ms for 5k to 50k items; going from 5k to 50k items adds about 0.03 ms in the worst case (everything in view). The Hi-Z test adds about 0.01 ms at 50k. Values below 0.1 ms sit near the GPU clock-step noise (the max column jumps to 0.12 in a few runs of the same work), so the cull is small against the 0.04 to 2 ms the draws take.

## What this does not cover
- CPU: submission, culling, uploads, per-frame cull setup and `RenderMeshIndirect` calls (the CPU side is where batching mostly pays).
- Shadow passes: ShadowCaster of these shaders, sun cascades, cached point-light cube faces, FaceCull/Sun* kernels. Only the main G-buffer pass and the screen cull were timed.
- Lighting, tiled deferred, Hi-Z pyramid build, AO, contact shadows. Valheim's real frame, overdraw from real bases, LOD, and the game's own mix of materials.
- Material families: the test makes one indirect draw per material, the mod merges materials of a family into one draw, so the mod's real draw count for food is at most what is shown.
- One GPU (RTX 4090) in the editor; a weaker card may weigh draw count and bandwidth differently. GPU clock steps make single sub-0.1 ms values uncertain by about 0.03 ms.
- Why Kajetan's quick benchmark showed only 0.43 ms: nothing in these numbers explains it as a GPU cost of the new shaders. Per case here, the 0.8.2 shaders save GPU time, between 0.02 ms (fire group) and 0.34 ms (400 food items).

## Where an optimization could pay (proposals, none built)
1. Nothing in the three shaders is slower, so none is needed for parity.
2. Fewer draws still pay: ours stays at 14 draws for the rugs and 17 for food because draws split by (mesh, material). Merging into a family per shader (as Creature's table does) lowers the draw count further; in these runs the saved time works out to about 0.4 to 0.6 microseconds per draw removed (food 40 and 400 cases), so merging 14 rug draws to a few would gain well under 0.01 ms. Perceptually lossless and bit-identical (same shader, same pixels). Cost: material-table support in WireRug/WireTwoSided (shaders and Instancing code), small gain for those.
3. Not worth it: the cull kernel (0.03-0.08 ms at 50k).
