# Wire's Shadows: context
0.7.2 ready to publish (2026-12-03): ground dark spots fixed for real (0.7.1 missed flat ground: it was classed a sheet and skipped the fix). Last release 0.7.1. Map size setting parked in backupQUALITY_WIP_20261203 (RestoreSource.cmd brings it back). Cached point-light cube shadow maps for placed lights, moving-caster maps, custom deferred lighting shader, coloured AO, contact shadows. The old long worklog is in backupCONTEXT_20261201MOD_CONTEXT_long.md.
## Architecture
- Shaders: source of truth C:\Users\kajet\LightRework\Assets\Shaders (Unity 6000.0.75f1), copies in shaders\. He builds the bundle (Wire > Build Light Occlusion bundle -> build\wirelightocclusion), copied to src\wiresshadows.bundle, then the DLL. Unity batch can't run while LightRework is open.
- Maps only as 16-bit native comparison depth in four sized pools (1024/512/256/128 by screen need, 1024 = vanilla's size at his quality). Cached faces hold the nearest surface with a slope bias (WireShadowFrontBack, rippled parts via DrawRippled + combine pass 5); lighting reads four hardware compares half a texel out (WireFiltered, 3x3 texel tent) plus FFXVI oriented bias (2 mm) and a lookup offset along the smooth G-buffer normal. No old non-native mode.
- Tessellated surfaces (_Tess + _Displacement > 0; in Valheim only the ground, Custom/Heightmap) are never sheets and cast through their own ShadowCaster pass (RippleWay) from a copy lowered along welded normals by _Displacement (Lowered; dropped on Heightmap rebuild/unload, GroundGone). Tar (Custom/Tar) is left out of the maps (Liquid).
- Ripple casters: Custom/Piece and Custom/StaticRock with _RippleDistance>0 cast through their own ShadowCaster pass (OnePass). 1x1, 2x1, 4x2 stone walls cast flat at 0.4 m (FlatWall, same material/ripple/face depth); wood must keep casting. Items and characters keep cut-out holes where Custom/Creature or Custom/Piece has _Cutoff>0 (cached: ClipMaterial; moving: WIRE_CUT variant of WireShadowDistance, ItemDraw).
- Moving maps: every light 1024 per face, characters/doors/just-placed/dropped items/machine parts; batched GS or per-face fallback. Lights carried or on ships/carts stay vanilla.
- Changes: placed, broken, machine, swapped looks all go through Notify(ChangeKind) -> PieceChangedCore -> PatchLists (lists patched) or PatchPrep (a light still gathering over frames). Swapped.cs hooks feast, fire logs, wear (not at load), fermenter, cooking fuel, plants, picked, traps.
- Maps only grow unless VRAM is short (Need/FitToMemory, VramShare .2); KeptMaps; AreaWait. Credits: AO Amplify MIT + GTAO, contact shadows Bend Studio Apache 2.0.
## Workflow
- Backup before every change: backup\<NAME>\ with Restore.cmd (DLL) and RestoreSource.cmd. Install = copy DLL to .new, move over, Gale profile Enngard + package\. Latest: QUALITY_WIP_20261203 (pre-0.7.1 state), TAR_20261203, GROUND_20261203. Bundle embedded from REVIEWFIX.
- Live Unity scene: %LOCALAPPDATA%\Temp\WireLive (copy dev\live_20261201), menu Wire; open only on request (Unity.exe -projectPath .. -executeMethod WireLive.Open). Scene lacks items on stands and portals (data has no stand items; portal cause unverified). Benchmark: mod 15.14 ms vs vanilla 18.86 ms (earlier build).
- Offline studies and probes: scene_repro\, dev\.
## His preferences here
- Changelog: only what players see; no Performance/Graphics card/"Not measured" lines (dropped for 0.7.0). Store texts (README, Nexus) get none of these changes: "it was destiny, not marketed features".
- Feasts, food on stands and placed pieces are cached maps, never moving maps. Moving maps: characters, doors, just-placed pieces, loose items, machine parts. Don't use a feast as the example for moving shadows.
- A frame late beats a stutter: a broken or taken piece redraws its face two frames after (about 2.8 ms a face; measure with the timing log if the hitch stays).
- Wants the sharpest possible player shadow; maps are already vanilla's size or better. High-res player map is his option, not asked yet.
## Decided and rejected (don't retry)
- 0.6.0-era detail experiments (global offsets, midpoint/nearest/hybrids, coverage IDs, silhouette caster, plane clearance): rejected in game; the shipped look is the ripple casters + nearest maps + FFXVI bias + smooth-normal offset he picked.
- Soft-edge filter tries in the scene (dev\live_20261201\wider): wider reads (just blur), B-spline (same as 2), straight-edge fit, magnified distance field (blobs). Filter 2 stays. Only more information (silhouette edge per texel, bigger maps) would help.
- Turned-face rule (black faces), per-facet offset (hard slivers).
## Open
- Picked numbers needing a measurement or his pick: PrepBudget 0.5 ms, ScratchCubes 4, VramShare .2, FaintEvery/LesserEvery, MaxWait, Scenery reach.
- Sun shadows at a lower rate (SUN_SHADOW_OPT_FEASIBILITY.md): Unity has no per-cascade rate; needs a measurement of the far-cascade cost first.
- High-res player shadow: per-light narrow map fitted to the player's sphere (~16 MB for 8 lights, new shader lookup); not started.
- Known incompatibility: Badgers Shading Overhaul (same lighting shader). Rules: no logs/counters/per-frame loops, no version bump or publish by me (see parent CLAUDE.md).
