# Graph Report - WiresShadows  (2026-12-09)

## Corpus Check
- 80 files · ~159,068 words
- Verdict: corpus is large enough that graph structure adds value.
- Unclassified: 33 file(s) not represented in the graph (top: .shader 17, .cginc 7, .compute 4)
- WARNING: 33 of 113 files seen (29%) have no supported extractor and are missing from this graph entirely. It may look complete while representing only part of the codebase.

## Summary
- 1403 nodes · 4141 edges · 66 communities (43 shown, 23 thin omitted)
- Extraction: 88% EXTRACTED · 12% INFERRED · 0% AMBIGUOUS · INFERRED: 493 edges (avg confidence: 0.85)
- Token cost: 0 input · 0 output

## Community Hubs (Navigation)
- Plugin Bootstrap & Config
- Shadow Cache Jobs & Colliders
- Shadow Map GPU Pass
- Station & Particle Shadows
- Config Entries
- GPU Cost Plans
- Sky Mask & Snow
- Far Lands Link & Depth
- Light Culling & Dungeons
- Instancing Face Culling
- Mesh Readback & Fingerprints
- Face Batch Drawing
- Dynamic Materials
- Instancing Release & Render Flags
- Kept Shadow Maps
- Light LOD & Armor Stands
- Harmony Transpilers
- Material Family Keys
- Machine & Particle Groups
- Ore & Mine Rocks
- Cache Depth Targets
- Doors & Ships
- GPU Bench & Occlusion
- Community 25
- Community 26
- Community 27
- Community 28
- Community 30
- Community 31
- Community 32
- Community 33
- Community 34
- Community 35
- Community 36
- Community 37
- Community 38
- Community 39
- Community 40
- Community 41
- Community 42
- Community 43
- Community 44
- Community 45
- Community 46
- Community 47
- Community 48
- Community 49
- Community 50
- Community 51
- Community 52
- Community 53
- Community 54
- Community 55
- Community 56
- Community 57
- Community 58
- Community 59
- Community 60
- Community 61
- Community 62
- Community 63
- Community 64
- Community 65

## God Nodes (most connected - your core abstractions)
1. `ShadowCache` - 483 edges
2. `Instancing` - 289 edges
3. `Tracked` - 98 edges
4. `WiresShadows` - 45 edges
5. `Occlusion` - 32 edges
6. `RigidSource` - 20 edges
7. `GpuBench` - 19 edges
8. `RigidKey` - 19 edges
9. `Owned` - 19 edges
10. `Plugin` - 19 edges

## Surprising Connections (you probably didn't know these)
- `Sun shadow list region cut (sweep along sun)` --semantically_similar_to--> `SUN_REGION (sun shadow list region cut, staged/installed)`  [INFERRED] [semantically similar]
  plans/SUN_SHADOW_LIST.md → workflow.md
- `Sun shadow culling per cascade` --semantically_similar_to--> `A1 sun view cut (proven pixel-identical in WireLive)`  [INFERRED] [semantically similar]
  NEXUS_DESCRIPTION.txt → plans/MASTER_PLAN.md
- `Dithered alpha with G-buffer 2 alpha particle flag` --semantically_similar_to--> `B1 VBAO dropped; B1b hybrid AO prototype`  [INFERRED] [semantically similar]
  PLAN_DEFERRED_PARTICLES.md → plans/MASTER_PLAN.md
- `A3 sun far bound and A4 one-mask pass rejected` --semantically_similar_to--> `Caching sun cascades is unsafe`  [INFERRED] [semantically similar]
  plans/MASTER_PLAN.md → SUN_SHADOW_OPT_FEASIBILITY.md
- `GPU diagnostic benchmark (native D3D11 query plugin, master benchmark)` --semantically_similar_to--> `WireGpuCost editor test (GPU cost harness)`  [INFERRED] [semantically similar]
  workflow.md → plans/WireGpuCost.cs.txt

## Import Cycles
- None detected.

## Hyperedges (group relationships)
- **Failed flame-follow shadow fixes sharing the single resting-origin cube limit** — audit_20261107_reprojection_warp, audit_20261107_single_cube_insufficient, status_flame_follow_attempts, status_stationary_fire_flicker [INFERRED 0.85]
- **Rejected visual experiments (PCSS, GI, point contact, deferred particles)** — status_pcss_rejected, status_gi_removed, status_point_contact_removed, plan_deferred_particles [INFERRED 0.75]
- **Staged cube then atomic six-face publish pattern** — geometry_fix_20261108_native_stage, machinery_handoff_worklog_20261109_staged_native_pcf, status_atomic_ready_map_guard [INFERRED 0.85]
- **New batching shaders measured by WireGpuCost** — plans_unbatched_wirecreature, plans_unbatched_wirerug, plans_unbatched_wiretwosided, plans_wiregpucost_cs, plans_batching_gpu_cost [EXTRACTED 1.00]
- **Bitmask/hybrid AO experiment chain** — plans_vbao, plans_hybrid_ao_cost, plans_hybrid_ao_report, workflow_vbao_saga [INFERRED 0.85]
- **Third-party license notices in Wire's Shadows** — shaders_wireao_license_amplifyocclusion, src_license_amplifyocclusion, src_license_bendsss [EXTRACTED 1.00]

## Communities (66 total, 23 thin omitted)

### Community 0 - "Plugin Bootstrap & Config"
Cohesion: 0.07
Nodes (6): WiresShadows, PieceAwake, GroundRebuilt, GroundUnloaded, ContainerVisual, TurretAwake

### Community 1 - "Shadow Cache Jobs & Colliders"
Cohesion: 0.04
Nodes (19): ShadowCache, AreaState, Pair, CachedFlatPass, OnePass, Search, Interacting, PlacedThisFrame (+11 more)

### Community 2 - "Shadow Map GPU Pass"
Cohesion: 0.06
Nodes (16): Instancing, CompactTile, MaterialStats, TreeGrow, TreeShake, SunTileBuffer, Active, Batch (+8 more)

### Community 3 - "Station & Particle Shadows"
Cohesion: 0.05
Nodes (17): PreviewSunShadow, PlayerGone, PluginGone, PreviewCreated, PreviewVisibilityChanged, EffectsMade, PlayerSpawned, ParticleCaster (+9 more)

### Community 4 - "Config Entries"
Cohesion: 0.05
Nodes (17): BuildWireLightBundle, AmbientOcclusion, On, OnAmplify, Bench, Now, PhaseName, Step (+9 more)

### Community 5 - "GPU Cost Plans"
Cohesion: 0.06
Nodes (47): GPU cost of the 0.8.2 batching shaders, Per-frame cull cost result (0.03-0.08 ms), Hybrid AO cost run (Valheim GTAO vs bitmask), Hybrid AO report (structures bitmask, foliage Valheim), Hybrid AO prototype, Ray traced AO reference scenes (bench, feast, room, yard, rack, corner, meadow, forest), Plan: forest sun shadow overhead (shadow list region cut), WirePieceCull Cull kernel shadow bit (flags & 2) (+39 more)

### Community 6 - "Sky Mask & Snow"
Cohesion: 0.07
Nodes (11): SkyMask, Snow, WearChanges, ShadowDrawGroup, PlacedByPlayer, StandGiven, StandTaken, WearVisualCycle (+3 more)

### Community 7 - "Far Lands Link & Depth"
Cohesion: 0.09
Nodes (7): FarLandsLink, LodFadeIn, GpuInst, GpuItem, Group, Inst, Owned

### Community 8 - "Light Culling & Dungeons"
Cohesion: 0.11
Nodes (3): CaptureItemRange, Prep, Tracked

### Community 10 - "Instancing Face Culling"
Cohesion: 0.10
Nodes (6): FaceTileJob, MeshWaitQueue, Roots, Waiters, EntrySpan, ShadowSpatialIndex

### Community 11 - "Mesh Readback & Fingerprints"
Cohesion: 0.12
Nodes (4): GeometryLayoutKey, Pool, Spot, VertexRun

### Community 13 - "Dynamic Materials"
Cohesion: 0.12
Nodes (5): DynamicMaterial, PropertySnapshot, MaterialEntry, MaterialFamily, ShadowDrawKey

### Community 14 - "Instancing Release & Render Flags"
Cohesion: 0.14
Nodes (6): RigidData, RigidGroup, RigidKey, RigidMembership, RigidSource, BatchKey

### Community 16 - "Light LOD & Armor Stands"
Cohesion: 0.13
Nodes (5): LightLodAwake, LightLodDestroy, LightLodEnable, LightWatch, WispOrbAwake

### Community 17 - "Harmony Transpilers"
Cohesion: 0.10
Nodes (5): Chunks, TextureCopies, TextureMutations, ClipState, StationaryFireFlicker

### Community 18 - "Material Family Keys"
Cohesion: 0.15
Nodes (5): FloatKey, TextureAddition, TextureChannel, TextureState, TrackedTexture

### Community 19 - "Machine & Particle Groups"
Cohesion: 0.20
Nodes (4): StandCaster, Caster, Fragment, Group

### Community 20 - "Ore & Mine Rocks"
Cohesion: 0.11
Nodes (7): OreHide, OreRebuild, OreVisibility, OreVisual, OreVisualSnapshot, DepositMined, FeastEaten

### Community 22 - "Doors & Ships"
Cohesion: 0.13
Nodes (3): PieceGone, SceneryDestroyed, SceneryDestroyedElsewhere

### Community 24 - "GPU Bench & Occlusion"
Cohesion: 0.18
Nodes (6): Occlusion, DoorMoves, Mover, PieceGone, Pyramid, Wanted

### Community 25 - "Community 25"
Cohesion: 0.15
Nodes (6): RippledFace, RippleRange, Job, LightCaster, Counter, MovingClear

### Community 26 - "Community 26"
Cohesion: 0.21
Nodes (3): SwapPatch, PlacedPatchParts, Range

### Community 28 - "Community 28"
Cohesion: 0.17
Nodes (7): VideoMemory, EnumAdapters1Fn, GetDesc1Fn, Info, QueryInterfaceFn, QueryVideoMemoryInfoFn, ReleaseFn

### Community 31 - "Community 31"
Cohesion: 0.18
Nodes (12): Handoff to ChatGPT: continue optimization (EDB5194F), Wire's Shadows MOD_CONTEXT (state 2026-12-09), Contact shadows (Bend Studio port), Lit weather and cloud shadows, Plan: cloud shadows, Custom/Clouds shader (exported stub, real math from DXBC), Cloud transmittance in the deferred sun pass, Master plan: optimization, VBAO, clouds, contact upgrades (+4 more)

### Community 32 - "Community 32"
Cohesion: 0.25
Nodes (4): DropLifecycle, FoodBecomesPiece, ItemDropAwake, PieceDestroy

### Community 34 - "Community 34"
Cohesion: 0.16
Nodes (14): Sconce 5 cm near plane experiment, Rule: exclude self-casters only for mod-added shadow lights, OwnShades(t) classification, Performance and linkage audit 2026-11-08, 2048 physics query cap with no overflow path, Double front/back pass per static face plus native conversion, VRAM footprint of native + distance maps (about 2544 MiB), STATUS ledger (Pointlight Rework to Wire's Shadows) (+6 more)

### Community 35 - "Community 35"
Cohesion: 0.18
Nodes (8): WPR fresh-source audit 2026-11-07, Moving map every-4th-frame origin mismatch, Native vs manual PCF footprint mismatch, WireFindSlot 3 mm light slot matching, Native comparison depth staging cube with atomic swap, Atomic staged native PCF publish and scissor padding, Atomic ready-map refresh guard in RenderFace, StationaryFireFlicker Harmony transpiler (m_movement to 0)

### Community 36 - "Community 36"
Cohesion: 0.23
Nodes (4): BatchUploadRanges, Range, DirtySlots, Count

### Community 37 - "Community 37"
Cohesion: 0.17
Nodes (12): Scope, AOApply, AOCompute, BatchCull, CachedFace, Contact, Mask, Moving (+4 more)

### Community 39 - "Community 39"
Cohesion: 0.18
Nodes (10): Machinery static/dynamic handoff worklog 2026-11-09, Dropped-item cached caster geometry, EquipmentEvents Harmony postfix on VisEquipment.UpdateLodgroup, Per-renderer face coverage for moving group hashes, Rain vs clear benchmark confound (13.49 ms vs 16.84 ms), Per-frame dynamic broadphase for unchanged state, Idle machine parts never in static cache, Eitr refinery source light vs moving casters (+2 more)

### Community 42 - "Community 42"
Cohesion: 0.22
Nodes (10): Static batching density trial 16 m, Profiler status codes 0-5 for cells, Architecture: instancing pools, cached cube maps, tiled receiver, AreaWait: defer map render until area objects exist, Cached light shadows (every light, no limit), GPU instancing and indirect rendering with Hi-Z culling, Where the time goes (house saves 3.94 ms, forest costs .16 ms), Static shadow chunks experiment 2026-11-20 (+2 more)

### Community 44 - "Community 44"
Cohesion: 0.20
Nodes (9): 0.8.2 prepared (batching of food, rugs, doors, fire pits, housings), Nexus description (Wire's Shadows), Flicker culling for distant/off-screen lights, Improved AO with coloured bounce, Performance claims: 62->75 fps inside, 68->80 outside (4090), Sun shadow culling per cascade, Tiled lighting, A1 sun view cut (proven pixel-identical in WireLive) (+1 more)

### Community 45 - "Community 45"
Cohesion: 0.33
Nodes (3): MachineAnim, MachineAwake, Machine

### Community 47 - "Community 47"
Cohesion: 0.22
Nodes (4): StreamingRemoval, Marker, Block, UVTag

### Community 48 - "Community 48"
Cohesion: 0.22
Nodes (7): Targeted cache invalidation fix and regressions log 2026-11-08, Renderer-bounds aware piece-change invalidation, Global no-shadow regression 2026-11-08, PieceChanged queues only affected cube faces, Wrong source variant / bundle mismatch root cause, 0.1.12 placed food and load-fade correction, SnapOnFirstMap instant fade after load/teleport

### Community 49 - "Community 49"
Cohesion: 0.25
Nodes (9): Point-light indirect illumination feasibility, Sparse voxel/probe GI and Enlighten, Screen-space GI option, Reflective shadow map / sparse surfel GI, One-bounce GI prototypes removed (v1, v2, flux cube), Sun caster culling and sun layer culling removed, Sun shadow optimization feasibility, Subtle indirect firelight idea (+1 more)

### Community 51 - "Community 51"
Cohesion: 0.22
Nodes (3): GpuBench, Active, ScopeNames

### Community 52 - "Community 52"
Cohesion: 0.22
Nodes (3): WorldAwake, PieceAwake, PickableItemLook

### Community 56 - "Community 56"
Cohesion: 0.33
Nodes (5): ChatGPT task brief 2026-12-05 (two open issues), Issue 1: dark shadow under building preview ghost, Ghosts set (placement ghosts excluded from light maps), Issue 2: hitch placing a piece near lights, Vanilla build-preview lag (Player.LateUpdate 5.4 ms)

### Community 58 - "Community 58"
Cohesion: 0.40
Nodes (6): Hybrid AO lab (bitmask on structures, GTAO on foliage), Custom/LitParticles material table, Plan: Valheim lit particles in deferred pass, dithered (SCRAPPED), Dithered alpha with G-buffer 2 alpha particle flag, Move (17 small sprites) vs stay forward (18 big planes) split, B1 VBAO dropped; B1b hybrid AO prototype

### Community 59 - "Community 59"
Cohesion: 0.40
Nodes (6): Penumbra/PCSS built and rejected, Penumbra and sun shadows research notes, PCSS contact-hardening mechanism, Point and sun PCSS prototype (rejected: looked ugly), Replace BuiltinShaderType.ScreenSpaceShadows for sun, Point and sun PCSS, contrast breathing, PCF widening rejected

### Community 60 - "Community 60"
Cohesion: 0.33
Nodes (6): ChangeKind, Broken, Machine, Other, Placed, Swapped

### Community 61 - "Community 61"
Cohesion: 0.50
Nodes (3): net472, Microsoft.NETFramework.ReferenceAssemblies (1.0.3), Microsoft.NET.Sdk

## Knowledge Gaps
- **97 isolated node(s):** `On`, `Full`, `Vanilla`, `Now`, `PhaseName` (+92 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 187 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **23 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `ShadowCache` connect `Shadow Cache Jobs & Colliders` to `Plugin Bootstrap & Config`, `Shadow Map GPU Pass`, `Station & Particle Shadows`, `Config Entries`, `Sky Mask & Snow`, `Far Lands Link & Depth`, `Light Culling & Dungeons`, `ShadowCache Lifecycle`, `Instancing Face Culling`, `Mesh Readback & Fingerprints`, `Face Batch Drawing`, `Dynamic Materials`, `Kept Shadow Maps`, `Light LOD & Armor Stands`, `Harmony Transpilers`, `Material Family Keys`, `Machine & Particle Groups`, `Ore & Mine Rocks`, `Cache Depth Targets`, `Doors & Ships`, `Cube Face Resources`, `Community 25`, `Community 26`, `Community 27`, `Community 29`, `Community 30`, `Community 32`, `Community 33`, `Community 36`, `Community 38`, `Community 40`, `Community 41`, `Community 43`, `Community 45`, `Community 52`, `Community 53`, `Community 54`, `Community 60`, `Community 62`?**
  _High betweenness centrality (0.373) - this node is a cross-community bridge._
- **Are the 3 inferred relationships involving `Tracked` (e.g. with `ShadowCache.Register()` and `ShadowCache.RentPrep()`) actually correct?**
  _`Tracked` has 3 INFERRED edges - model-reasoned connections that need verification._
- **What connects `On`, `Full`, `Vanilla` to the rest of the system?**
  _97 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Plugin Bootstrap & Config` be split into smaller, more focused modules?**
  _Cohesion score 0.06538987688098495 - nodes in this community are weakly interconnected._
- **Why does `Instancing` connect `Shadow Map GPU Pass` to `Plugin Bootstrap & Config`, `Config Entries`, `Sky Mask & Snow`, `Far Lands Link & Depth`, `Instancing Face Culling`, `Mesh Readback & Fingerprints`, `Face Batch Drawing`, `Dynamic Materials`, `Instancing Release & Render Flags`, `Light LOD & Armor Stands`, `Harmony Transpilers`, `Material Family Keys`, `Machine & Particle Groups`, `Ore & Mine Rocks`, `Doors & Ships`, `Community 26`, `Community 29`, `Community 30`, `Community 32`, `Community 33`, `Community 36`, `Community 38`, `Community 41`, `Community 46`, `Community 47`, `Community 52`, `Community 53`, `Community 54`, `Community 55`, `Community 57`?**
  _High betweenness centrality (0.288) - this node is a cross-community bridge._
- **Should `Shadow Cache Jobs & Colliders` be split into smaller, more focused modules?**
  _Cohesion score 0.04490106544901065 - nodes in this community are weakly interconnected._
- **Why does `Occlusion` connect `GPU Bench & Occlusion` to `Plugin Bootstrap & Config`, `Shadow Map GPU Pass`, `Config Entries`, `Sky Mask & Snow`, `Far Lands Link & Depth`, `Instancing Face Culling`, `Face Batch Drawing`, `Dynamic Materials`, `Ore & Mine Rocks`, `Community 53`, `Community 54`, `Cache Depth Targets`, `Community 57`, `Community 29`?**
  _High betweenness centrality (0.031) - this node is a cross-community bridge._