# Wire's Shadows: the batching system

Read this before touching batching or saying what is or isn't batched. Written 2026-12-10 from all
of `src/Instancing*.cs` and `shaders/WirePieceCull.compute`. Code graph: `_batching_graph/graphify-out/`
(`graphify query "..." --graph _batching_graph/graphify-out/graph.json`).

## Files
| File | Holds |
|---|---|
| Instancing.cs | data model, per-frame driver, GPU upload/layout, mesh pools, registration, point-light face draws, rain mask, reflection probe, Piece/MaterialMan/snow hooks |
| .Materials.cs | material families + per-material table (`WIRE_MATERIAL_TABLE`), so different materials share one draw |
| .TextureArrays.cs | family textures merged into arrays (`WIRE_TEXTURE_ARRAYS`), refreshed if another mod edits a texture |
| .Compact.cs | 256-member tiles that pack the visible lists |
| .Still.cs | world objects (ZNetView): which count as still, face-only takes, tree shake/regrow holds, StaticPhysics, break chunks |
| .Rigid.cs | moving things (dropped items, falling logs, debris, machine parts, stand items): Unity instancing with Valheim's shader, main camera only |
| .Dynamic.cs | Rigid things whose materials fit Piece/Rock go indirect through our shaders instead (`Dynamic` groups, no occlusion test) |
| .Doors.cs | doors/gates: batched, matrices re-read only while swinging |
| .Ore.cs | MineRock/MineRock5: re-registered when parts hide or the combined mesh rebuilds |
| .Sun.cs | per-cascade sun caster lists |
| .Sort.cs | vegetation batches reordered nearest first, one a frame after the camera moves 8 m |

## Data model
Renderer part -> `Inst` (a GPU slot: `GpuInst` matrices, `GpuItem` box/LOD/flags).
Same mesh part + material + renderer settings -> `Batch` (one indirect command, fixed member order).
Same material family + settings + vertex-layout `Pool` -> `Group` (one screen draw, one shadow draw).
`Owned` = everything taken from one piece or world object. Meshes are read back from the GPU once into the pool;
identical geometry is shared.
GpuItem flags: 1 screen, 2 casts, 8 LOD, 16 point-light maps, 32 crossfades, 64 dynamic.

## Who gets batched (`RegisterPiece`, `World`, `BatchShader`)
- Shaders: Custom/Piece, Custom/StaticRock (not fresnel), Custom/Vegetation (not metal map),
  Custom/Creature (still parts, no glow/styles/snow/HSV), Custom/Rug (no shadow list), Standard TwoSided (cutout), Standard and Standard (Specular setup) (opaque/cutout, detail maps; drawn by WireTwoSided, `_WireOneSided`/`_WireSpecular`; no blend, parallax, spec map).
- Pieces: nearly all, doors included, pickables/plants included. Machine housings only: smelter, kilns,
  oven, bathtub, item stands, turrets, shield generator, windmill, armor stand, incinerator, blast furnace, eitr refinery, artisan station, lava lantern (still part only). Portals stay: TeleportWorld writes its own material. Custom/Grass (WireGrass) and Custom/FlowOpaque (WireFlow) too. Mirrored parts (negative determinant) stay Valheim's unless WireTwoSided draws them: indirect draws don't flip culling (spinning wheel housing is "low").
- Left to Valheim: pieces with a parent (ships, carts), Ship/Vagon/Windmill/Turret/Smelter/ItemStand/ArmorStand/
  TeleportWorld/ShieldGenerator/MaterialVariation (except the housings above), non-door Animators,
  property blocks that change the look (highlight, burning), two-sided shadow casting,
  SpeedTree/by-width LOD fades.
- World objects: only if no animator or non-kinematic body and every script is in `s_worldScripts`
  (plus pickable/plant, minerock/WearNTear cases). Settled logs yes.
- Dropped items: ALREADY instanced (Rigid) unless they have an Animator or LODGroup, or a material
  without instancing / deferred pass.
- Other shaders: Valheim draws them on screen; a "FaceOnly" copy still feeds the point-light maps.

## Each frame (`Frame`, main camera)
pending registrations -> Rigid -> doors -> bounds -> `Send` (only what changed) -> GPU `Cull` (only when
camera, pieces, depth pyramid or a crossfade changed: LOD, frustum, Hi-Z for screen) -> Compact ->
`SunPrepare` -> `RenderMeshIndirect` per group (screen list, shadow list).

## Lists
- Screen list: in view and not occluded.
- Shadow list: every casting part in LOD range. Used by: sun (via per-cascade filtered copy),
  reflection probe (`ProbeDraw`), rain mask (`DrawMask`).
- Face lists: `FaceCull` picks per point-light cube face; drawn from command buffers (`FaceDraw`),
  `OnePass`/`ShadowCache` ask `NearBatches`.

## The originals
Stay in place with `forceRenderingOff`. Gameplay and colliders untouched.
- Rain mask (every 1 s): Piece/Rock groups drawn from batches by `Hidden/WireRainMask`; other groups
  have originals switched on for that render.
- Reflection probe: draws the batches (NOT the originals, whatever the header comment in Instancing.cs says),
  except Rigid things, whose originals are lent only to relevant auxiliary views. A full-view fast path conservatively restores all if the last main submission layer union is included; narrower views check live layer values. Nested cameras track their loans separately.
- `Pause` (benchmark) and FarLands hiding are handled through the same switch.

## Sun culling (D3D11, setting "Sun cascade selection")
Per cascade, before Unity draws it: capture its matrix (`WireSunProjection`) -> `SunDepthTiles` (once) ->
`SunSeen` -> `SunTiles`/`SunPack` drop casters that are off the cascade, outside the view stretched
toward the sun, or fall on nothing visible. Restored afterwards for other lights.
Trap: a cull test that matches pixel for pixel can mean the cull never ran. Check counts drop.

## What tells it something changed
`Changed(component)`: Piece.Awake, ZNetView.Awake, MaterialMan block update, snow visual, `Swapped.cs`
(feast, fire logs, wear, crops, fermenter...), doors (`Hooks.DoorState`), ore, trees.
Removal: `Gone` (Piece), `StillGone` (ZNetView), `RigidRemoveItem/Renderer`.

## Shaders and bundle
WirePiece/Rock/Vegetation/Creature/Rug/TwoSided are Valheim's compiled shaders rewritten to read
`_WireInst[_WireList[id]]` (WireBatch.cginc). Command buffer draws pass the command index through
`unity_BaseCommandID` + `unity_IndirectDrawArgs`. Shader source lives in `shaders/`, is copied to
`LightRework\Assets\Shaders`, he builds the bundle, it goes to `src/wiresshadows.bundle`.
LightRework's `BuildWireLightBundle.cs` is the real one: edit that, never overwrite it with an older copy.

## Not done
- Portals, armor stands, ships, carts, animated pieces; moving parts of machines go through Rigid only.
- Front-to-back only for vegetation (.Sort.cs). Measured 2026-12-10 (plans/WireSortCost.cs.txt, 4090): forest G-buffer 1.05 to 0.79 ms; in his house pieces would save 0.05 ms and rocks nothing, and pieces rely on the fixed order against flicker. Sorting toward the sun gains nothing: forest shadow maps cost 0.31 ms in any order (0.00 saved).
- No native multi-draw (one API draw per batch). Measured 2026-12-10 on his PC: 0.72 us per batch per frame in the sun (4 cascades); big bases have 440-580 batches, so at most ~0.4 ms.
- Rigid submission is per-frame CPU work, unlike the static batches.

## Property blocks (`Block` in Instancing.cs)
Batched despite a MaterialMan block: `_UVOffset`, `_SnowLevel` (no Custom/Piece program reads it),
`_TakingAshlandsDamage` <= 0.5 (set back to 0 after a burn, block stays). Not for face-only parts.
Highlight, active burning and unknown blocks go to Valheim.
